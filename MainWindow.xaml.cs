using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using System.ComponentModel;
using System.Text.Json;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
// .NET 10 marks the WPF fluent theme switch as experimental.
#pragma warning disable WPF0001

namespace Mhw;

internal sealed class Row(Mod package, int rank, string status, int matches, bool deployed, bool canDeploy)
{
    public Mod Package { get; } = package;
    public int Rank { get; } = rank;
    public string Status { get; } = status;
    public bool Deployed { get; } = deployed;
    public bool CanDeploy { get; } = canDeploy;
    public string Name => Package.Name;
    public string DisplayName => Package.Favorite ? "★ " + Name : Name;
    public List<FileHit> FileHits { get; set; } = [];
    public int SearchRank => FileHits.Any(h => h.OwnerId == Package.Id) ? 2 : FileHits.Count > 0 ? 1 : 0;
    public override string ToString() => Name;
    public long Size => Package.ArchiveSize ?? Package.Files.Sum(f => f.Size);
    public string SizeText => Inventory.Size(Size);
    public DateTime? Created => Package.Created;
    public DateTime? Added => Package.AddedAt?.LocalDateTime ?? Package.Created;
    public DateTime? Installed => Package.LastInstalledAt?.LocalDateTime;
    public string AddedText => Added?.ToString("dd MMM yyyy") ?? "—";
    public string InstalledText => Installed?.ToString("dd MMM yyyy") ?? "—";
    public string StatusLabel => Status == "Partial" ? $"Partial · {matches}/{Count}" : Status;
    public string ToggleHint => (Deployed ? "Uninstall " : "Install ") + Name;
    public string StatusColor => Status switch { "Installed" => "#24633F", "Conflicting" => "#9D1732", "Partial" => "#815414", _ => "#505055" };
    public string Category => Package.Category;
    public int Count => Package.Count;
    public string Files => $"{Package.Active.Count} / {Package.Count}";
}
internal record FilterLabel(string Label, int Count);
public sealed class SidebarLayoutGrid : Grid
{
    protected override Size MeasureOverride(Size available)
    {
        // Constrain the sidebar before measuring children, even when the saved width
        // and the library's minimum width exceed the current client area.
        if (double.IsFinite(available.Width) && ColumnDefinitions.Count == 3)
        {
            var sidebar = ColumnDefinitions[0];
            sidebar.MaxWidth = Math.Max(sidebar.MinWidth,
                available.Width - ColumnDefinitions[1].Width.Value - ColumnDefinitions[2].MinWidth);
        }
        return base.MeasureOverride(available);
    }
}

public partial class MainWindow : Window
{
    readonly Library lib;
    readonly ResourceDictionary palette = new();
    readonly string preferencesPath;
    record PaneWidths(double Archive, double Details, double Sharing);
    record Preferences(bool Dark = true, bool IgnoreRoot = false, string Sort = "Added", bool Descending = true, int Layout = 0, double SidebarWidth = 190, PaneWidths? Inspector = null);
    string filter = "All";
    string? feedback;
    string? focusAfterRun;
    Preferences prefs;
    FileNode? tree;
    bool refreshing;
    bool busy;
    GameChanges? gameChanges;
    string? monitoredRevision;
    readonly System.Windows.Threading.DispatcherTimer changeTimer = new() { Interval = TimeSpan.FromSeconds(1.3) };
    internal MainWindow(Library library)
    {
        lib = library;
        preferencesPath = Path.Combine(lib.Root, "interface.json");
        prefs = new();
        if (File.Exists(preferencesPath))
            try { prefs = JsonSerializer.Deserialize<Preferences>(File.ReadAllBytes(preferencesPath)) ?? new(); } catch (JsonException) { }
        ApplyThemeMode();
        InitializeComponent();
        Resources.MergedDictionaries.Add(palette);
        SidebarColumn.Width = new GridLength(double.IsFinite(prefs.SidebarWidth) && prefs.SidebarWidth >= SidebarColumn.MinWidth
            ? prefs.SidebarWidth : 190);
        if (prefs.Inspector is { Archive: > 0 and <= 1, Details: > 0 and <= 1, Sharing: > 0 and <= 1 } panes)
        {
            ArchiveColumn.Width = new GridLength(panes.Archive, GridUnitType.Star);
            DetailsColumn.Width = new GridLength(panes.Details, GridUnitType.Star);
            SharingColumn.Width = new GridLength(panes.Sharing, GridUnitType.Star);
        }
        Width = Math.Min(Width, Math.Max(MinWidth, SystemParameters.WorkArea.Width - 16));
        Height = Math.Min(Height, Math.Max(MinHeight, SystemParameters.WorkArea.Height - 16));
        Palette();
        if (prefs.Layout == 0) { prefs = prefs with { Sort = "Added", Descending = true, Layout = 1 }; SavePreferences(); }
        AllNav.IsChecked = true;
        DarkMode.IsChecked = prefs.Dark;
        IgnoreRoot.IsChecked = prefs.IgnoreRoot;
        DarkMode.Checked += ThemeClick;
        DarkMode.Unchecked += ThemeClick;
        IgnoreRoot.Checked += RootClick;
        IgnoreRoot.Unchecked += RootClick;
        Refresh();
        Loaded += (_, _) => { SyncMonitor(); changeTimer.Start(); };
        Closed += (_, _) => { changeTimer.Stop(); CloseLogCapture(); gameChanges?.Dispose(); cacheWatcher?.Dispose(); };
        changeTimer.Tick += (_, _) =>
        {
            if (!busy) PollCache();
            if (!busy && gameChanges?.IsStale(lib.State) == true) ChangedHint.Visibility = Visibility.Visible;
        };
        Closing += (_, e) => { if (busy) e.Cancel = true; };
    }
    void Refresh(string? id = null, bool selectFirst = false)
    {
        GameText.Text = lib.State.Game == "" ? "Choose your game folder to begin" : lib.State.Game;
        if (!selectFirst) id ??= (ModsGrid.SelectedItem as Row)?.Package.Id;
        SyncOrganization();
        var all = lib.State.Mods.Select((m, i) =>
        {
            var status = Inventory.Status(m, lib.State.Disk);
            var matches = status == "Partial" ? m.Files.Count(f => lib.State.Disk.GetValueOrDefault(f.Path)?.Hash == f.Hash) : 0;
            var eligible = prefs.IgnoreRoot ? Inventory.EligiblePaths(m, true) : null;
            return new Row(m, i + 1, status, matches, eligible == null ? m.Active.Count > 0 : m.Active.Any(eligible.Contains),
                eligible == null ? m.Count > 0 : eligible.Count > 0);
        }).ToList();
        UndoButton.Visibility = lib.State.Undo == null ? Visibility.Collapsed : Visibility.Visible;
        UndoButton.ToolTip = lib.State.Undo?.Label;
        UndoButton.Content = "Undo last deployment";
        foreach (var nav in new[] { AllNav, InstalledNav, PartialNav, ConflictNav, OffNav, FavoritesNav })
        {
            var key = (string)nav.Tag;
            nav.Content = new FilterLabel(key == "All" ? "All mods" : key, key == "All" ? all.Count : key == "Favorites" ? all.Count(r => r.Package.Favorite) : all.Count(r => r.Status == key));
            System.Windows.Automation.AutomationProperties.SetName(nav, key == "All" ? "All mods" : key);
        }
        var query = SearchBox.Text.Trim();
        var fileHits = lib.FindFiles(query);
        foreach (var row in all)
            if (fileHits.TryGetValue(row.Package.Id,out var hits)) row.FileHits = hits;
        var tag = selectedTag;
        var rows = all.Where(r => (filter == "All" || r.Status == filter || (filter == "Favorites" && r.Package.Favorite)) &&
            (tag == null || r.Package.Tags.Contains(tag,Paths.CI)) &&
            (r.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || r.Category.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            r.Package.Family.Contains(query,StringComparison.OrdinalIgnoreCase) || r.Package.Notes.Contains(query,StringComparison.OrdinalIgnoreCase) ||
            r.FileHits.Count != 0 || r.Package.Tags.Any(t => t.Contains(query,StringComparison.OrdinalIgnoreCase)) || Path.GetFileName(r.Package.Source).Contains(query, StringComparison.OrdinalIgnoreCase))).ToList();
        LibraryHeading.Text = filter == "All" ? "Mod library" : filter;
        LegacySnapshot.Visibility = File.Exists(Path.Combine(lib.Root, "Legacy", "mods.db")) ? Visibility.Visible : Visibility.Collapsed;
        EmptyView.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = all.Count == 0 ? "Drop a mod archive to get started" : "No matching mods";
        EmptyAction.Visibility = all.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        refreshing = true;
        ModsGrid.ItemsSource = rows;
        ApplySort();
        ModsGrid.SelectedItem = rows.FirstOrDefault(r => r.Package.Id == id) ?? ModsGrid.Items.OfType<Row>().FirstOrDefault();
        refreshing = false;
        ShowDetails();
        if (IsLoaded) SyncMonitor();
        StatusText.Text = feedback ?? $"{rows.Count:N0} of {all.Count:N0} entries    ·    Drop an archive, mod folder or loadout to import";
    }
    void SyncMonitor()
    {
        if (monitoredRevision == lib.State.Revision) return;
        monitoredRevision = lib.State.Revision;
        SyncLogCapture();
        SyncCache();
        if (gameChanges != null && Paths.CI.Equals(gameChanges.Game, lib.State.Game)) { gameChanges.Update(lib.State); return; }
        gameChanges?.Dispose(); gameChanges = null;
        if (Directory.Exists(lib.State.Game))
            try { gameChanges = new GameChanges(lib.State); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
    }
    void ShowDetails(bool preserveChecks = false)
    {
        if (!preserveChecks) fileChecks.Clear();
        var row = ModsGrid.SelectedItem as Row;
        var count = ModsGrid.SelectedItems.Count;
        Actions.IsEnabled = row != null;
        ArchivePane.IsEnabled = DetailsPane.IsEnabled = SharingPane.IsEnabled = count == 1;
        FileActions.IsEnabled = count == 1;
        MoreButton.IsEnabled = count == 1;
        EnableButton.Content = count > 1 ? $"Enable {count}" : "Enable";
        DisableButton.Content = count > 1 ? $"Disable {count}" : "Disable";
        DetailTitle.Text = row == null ? "Package files" : row.Name;
        if (count > 1) DetailTitle.Text = $"{count} mods selected";
        var matched = row?.FileHits.Count > 0 ? row.FileHits.Select(h => h.Path).ToHashSet(Paths.CI) : null;
        tree = row == null ? null : FileNode.Build(row.Package, lib.State, prefs.IgnoreRoot,
            ConflictsOnly.IsChecked != true && matched == null ? null : f => (matched == null || matched.Contains(f.Path)) && (ConflictsOnly.IsChecked != true || lib.Shared(f.Path) ||
                (lib.State.Disk.GetValueOrDefault(f.Path)?.Hash is string hash && hash != f.Hash)), fileChecks);
        FilesTree.ItemsSource = tree == null ? null : new[] { tree };
        ShowPreview(row?.Package);
        FileInfoText(row?.Package, null);
    }
    void FileInfoText(Mod? mod, FileNode? node)
    {
        var file = node?.File;
        var shared = mod == null ? [] : lib.Overlaps(mod, file == null ? mod.Files : [file]);
        SharingTitle.Text = $"Shared archives ({shared.Length})";
        SharingList.ItemsSource = shared.Select(m => new { m.Id, Label = Path.GetFileName(m.Source) + (m.Group == "" ? "" : " · " + m.Group) });
        if (mod == null) { DetailsBox.Text = "Import a package or migrate your existing mod cache."; return; }
        var row = ModsGrid.SelectedItem as Row;
        var context = row?.FileHits.Count > 0 && file == null ? string.Join("\n",row.FileHits.Take(5).Select(h => h.Path + " · active owner: " + h.Owner)) + "\n\n" : "";
        if (mod.Tags.Count > 0) context += "Tags · " + string.Join(", ",mod.Tags) + "\n";
        if (mod.Family.Length > 0) context += "Variant group · " + mod.Family + "\n";
        if (mod.Notes.Length > 0) context += mod.Notes + "\n\n";
        var text = context + $"{mod.Source}\n{Inventory.Size(mod.ArchiveSize ?? 0)}    ·    {mod.Count:N0} package files    ·    {mod.Active.Count:N0} active";
        text += "\nAdded   " + (mod.AddedAt?.ToLocalTime().ToString("g") ?? "Unknown") + (mod.AddedFromCache ? "   (legacy cache date)" : "");
        text += "\nLast installed   " + (mod.LastInstalledAt?.ToLocalTime().ToString("g") ?? "No recorded install time");
        if (file != null)
        {
            text += $"\n\n{Path.Combine(lib.State.Game, file.Path.Replace('/', '\\'))}\n{Inventory.Size(file.Size)}    ·    {node!.State}\nActive owner: {lib.Owner(file.Path)}\nPackage SHA-256: {file.Hash}";
            var diskHash = lib.State.Disk.GetValueOrDefault(file.Path)?.Hash;
            if (diskHash != null && diskHash != file.Hash)
            {
                text += "\nInstalled SHA-256: " + diskHash;
                var matches = lib.State.Mods.Where(m => m.Files.Any(f => Paths.CI.Equals(f.Path, file.Path) && f.Hash == diskHash)).Select(m => m.Name);
                text += "\nInstalled content matches: " + string.Join(", ", matches.DefaultIfEmpty("No library match"));
            }
            var identical = shared.Where(m => m.Files.Any(f => Paths.CI.Equals(f.Path, file.Path) && f.Hash == file.Hash)).Select(m => m.Name).ToArray();
            if (shared.Length > 0)
                text += "\nIdentical copies: " + (identical.Length == 0 ? "None" : string.Join(", ", identical)) + "\n" + lib.PriorityPreview(mod, file);
        }
        DetailsBox.Text = text;
    }
    void FileSelected(object sender, RoutedPropertyChangedEventArgs<object> e) => FileInfoText((ModsGrid.SelectedItem as Row)?.Package, e.NewValue as FileNode);
    void NodeFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        if (sender is CheckBox box && ItemsControl.ContainerFromElement(FilesTree, box) is TreeViewItem)
        {
            for (DependencyObject? p = box; p != null; p = System.Windows.Media.VisualTreeHelper.GetParent(p))
                if (p is TreeViewItem item) { item.IsSelected = true; break; }
        }
    }
    void ApplyThemeMode()
    {
        ThemeMode = prefs.Dark ? ThemeMode.Dark : ThemeMode.Light;
        if (Application.Current is { } app) app.ThemeMode = ThemeMode;
        if (logViewer != null) logViewer.ThemeMode = ThemeMode;
        if (crashViewer != null) crashViewer.ThemeMode = ThemeMode;
    }

    void Palette()
    {
        var dark = prefs.Dark;
        void Brush(string key, string day, string night)
        {
            var color = (Color)ColorConverter.ConvertFromString(dark ? night : day);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            palette[key] = brush;
        }
        Brush("MatchInk", "#176637", "#86DBA3"); Brush("DifferentInk", "#944509", "#FFAB61");
        Brush("Canvas", "#F2F2F3", "#0C0C0D"); Brush("Panel", "#FFFFFF", "#161618");
        Brush("Alternate", "#F5F5F6", "#1B1B1E"); Brush("Ink", "#1A191C", "#F5F4F5");
        Brush("Muted", "#55545A", "#B9B8BD"); Brush("Rule", "#D6D5D8", "#39383C");
        Brush("Accent", "#AF1533", "#FF586E"); Brush("Wash", "#E9E9EB", "#262629");
        Brush("ActiveNav", "#F6DFE3", "#432128");
        palette["TextControlBackgroundDisabled"] = palette["Alternate"];
        palette["TextControlForegroundDisabled"] = palette["Muted"];
        palette["TextControlBorderBrushDisabled"] = palette["Rule"];
        FilesTree.Resources[SystemColors.HighlightBrushKey] = palette["ActiveNav"];
        FilesTree.Resources[SystemColors.HighlightTextBrushKey] = palette["Ink"];
        FilesTree.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = palette["Wash"];
        FilesTree.Resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = palette["Ink"];
    }
    void FilterChanged(object sender, RoutedEventArgs e)
    {
        filter = (string)((RadioButton)sender).Tag;
        if (IsLoaded && !busy) { feedback = null; Refresh(); }
    }
    void ClearFilters(object sender, RoutedEventArgs e) { feedback = null; selectedTag = null; TagFilter.Content = "All tags  ▾"; AllNav.IsChecked = true; SearchBox.Clear(); Refresh(); }
    void Reveal(string id) { selectedTag = null; TagFilter.Content = "All tags  ▾"; AllNav.IsChecked = true; SearchBox.Clear(); focusAfterRun = id; Refresh(id); ModsGrid.ScrollIntoView(ModsGrid.SelectedItem); }
    void OpenSidebarMenu(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        button.ContextMenu.IsOpen = true;
    }
    void Shortcut(object sender, KeyEventArgs e)
    {
        if (busy) return;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F) { SearchBox.Focus(); SearchBox.SelectAll(); }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O) ImportClick(sender, e);
        else if (e.Key == Key.F5) RefreshClick(sender, e);
        else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocusWithin) SearchBox.Clear();
        else return;
        e.Handled = true;
    }
    void DividerDragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (!e.Canceled) SaveDividerLayout(sender);
    }

    void DividerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right) SaveDividerLayout(sender);
    }

    void SaveDividerLayout(object divider)
    {
        if (divider == SidebarDivider)
        {
            var width = SidebarColumn.Width.Value;
            if (width == prefs.SidebarWidth) return;
            prefs = prefs with { SidebarWidth = width };
        }
        else
        {
            var archive = ArchiveColumn.Width.Value;
            var details = DetailsColumn.Width.Value;
            var sharing = SharingColumn.Width.Value;
            var total = archive + details + sharing;
            var panes = new PaneWidths(archive / total, details / total, sharing / total);
            if (panes == prefs.Inspector) return;
            prefs = prefs with { Inspector = panes };
        }
        SavePreferences();
    }

    void SavePreferences()
    {
        try
        {
            File.WriteAllText(preferencesPath + ".new", JsonSerializer.Serialize(prefs));
            File.Move(preferencesPath + ".new", preferencesPath, true);
        }
        catch (IOException ex) { StatusText.Text = ex.Message; }
    }
    void ApplySort()
    {
        var column = ModsGrid.Columns.FirstOrDefault(c => c.SortMemberPath == prefs.Sort) ?? ModsGrid.Columns.First(c => c.SortMemberPath == "Added");
        var direction = prefs.Descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        var view = CollectionViewSource.GetDefaultView(ModsGrid.ItemsSource);
        using (view.DeferRefresh())
        {
            view.SortDescriptions.Clear();
            if (!string.IsNullOrWhiteSpace(SearchBox.Text)) view.SortDescriptions.Add(new("SearchRank", ListSortDirection.Descending));
            view.SortDescriptions.Add(new(column.SortMemberPath, direction));
            if (column.SortMemberPath != "Rank") view.SortDescriptions.Add(new("Rank", ListSortDirection.Ascending));
        }
        foreach (var col in ModsGrid.Columns) col.SortDirection = col == column ? direction : null;
    }
    void SortGrid(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        bool recent = e.Column.SortMemberPath is "Added" or "Installed" or "Created";
        prefs = prefs with { Sort = e.Column.SortMemberPath, Descending = e.Column.SortDirection == null ? recent : e.Column.SortDirection == ListSortDirection.Ascending };
        ApplySort(); SavePreferences();
    }
    void ThemeClick(object sender, RoutedEventArgs e)
    {
        prefs = prefs with { Dark = DarkMode.IsChecked == true };
        ApplyThemeMode();
        Palette();
        SavePreferences();
    }
    void RootClick(object sender, RoutedEventArgs e)
    {
        prefs = prefs with { IgnoreRoot = IgnoreRoot.IsChecked == true }; SavePreferences(); Refresh();
    }
    void RefreshClick(object sender, RoutedEventArgs e) => _ = Run(async () =>
    {
        if (!GameReady()) return;
        StatusText.Text = "Checking installed files…";
        await Task.Run(() => lib.RefreshInventory());
        ChangedHint.Visibility = Visibility.Collapsed;
        feedback = "Game files checked · library status is up to date";
    });
    void SaveLoadout(object sender, RoutedEventArgs e)
    {
        var picker = new SaveFileDialog { Filter = "MHW loadout|*.mhwloadout", DefaultExt = ".mhwloadout", FileName = "My loadout" };
        if (picker.ShowDialog(this) == true) _ = Run(() =>
        {
            Loadouts.Save(picker.FileName, lib.State);
            var next = lib.Copy();
            next.CurrentLoadout = new(Path.GetFileNameWithoutExtension(picker.FileName),Loadouts.Signature(next));
            lib.Save(next);
            return Task.CompletedTask;
        });
    }
    void LoadLoadout(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "MHW loadouts|*.mhwloadout;*.mlf;mods.db|MHW Mod Manager loadout|*.mhwloadout|Legacy loadout or database|*.mlf;mods.db" };
        if (picker.ShowDialog(this) == true) _ = RestoreFile(picker.FileName);
    }
    void LegacyClick(object sender, RoutedEventArgs e) => _ = RestoreFile(Path.Combine(lib.Root, "Legacy", "mods.db"));
    Task RestoreFile(string filename) => SwitchLoadout(Path.GetFileNameWithoutExtension(filename), filename, null);
    Task SwitchLoadout(string name, string? filename, Loadout? snapshot) => Run(async () =>
        {
            if (!GameReady()) return;
            var next = lib.Copy();
            var notes = await Task.Run(() => snapshot == null ? Loadouts.Restore(filename!, next) : Loadouts.Restore(snapshot,next));
            var changes = await Task.Run(() => lib.ReviewSelections(next));
            foreach (var group in next.Mods.Where(m => m.Family.Length > 0 && m.Active.Count > 0).GroupBy(m => m.Family,Paths.CI).Where(g => g.Count() > 1))
                notes.Add("Saved loadout enables multiple variants in " + group.Key + ": " + string.Join(", ",group.Select(m=>m.Name)));
            var ranks = lib.State.Mods.Select((m,i) => (m.Id,i)).ToDictionary(x => x.Id,x => x.i);
            notes.AddRange(next.Mods.Select((m,i) => (m,i)).Where(x => ranks[x.m.Id] != x.i)
                .Select(x => $"{x.m.Name} · priority {ranks[x.m.Id]+1} → {x.i+1}"));
            if (!ReviewDeployment("Load loadout", name, changes, "Apply loadout", string.Join("\n",notes))) return;
            Loadouts.Save(Path.Combine(lib.Root, "Previous.mhwloadout"), lib.State);
            next.CurrentLoadout = new(name, Loadouts.Signature(next));
            await Task.Run(() => lib.Apply(next, undoLabel: "Load " + name));
        });
    void SearchChanged(object sender, TextChangedEventArgs e) { if (IsLoaded && !busy) Refresh(selectFirst: true); }
    void Selected(object sender, SelectionChangedEventArgs e) { if (IsLoaded && !refreshing) ShowDetails(); }
    string? Folder(string title, string? start = null)
    {
        var d = new OpenFolderDialog { Title = title };
        if (Directory.Exists(start)) d.InitialDirectory = start;
        return d.ShowDialog(this) == true ? d.FolderName : null;
    }
    string[] Files(bool many)
    {
        var d = new OpenFileDialog { Multiselect = many, Filter = "Mod archives|*.zip;*.rar;*.7z", Title = "Choose mod archive" };
        return d.ShowDialog(this) == true ? d.FileNames : [];
    }
    CancellationTokenSource? cancellation;
    CancellationToken ImportToken => cancellation?.Token ?? CancellationToken.None;
    void CancelClick(object sender, RoutedEventArgs e)
    {
        cancellation?.Cancel(); CancelButton.IsEnabled = false; StatusText.Text = "Finishing the current file…";
    }
    async Task Run(Func<Task> action, bool cancellable = false, bool cleanCancelledImport = true)
    {
        if (busy) return;
        busy = true; feedback = null; focusAfterRun = null;
        foreach (var part in new UIElement[] { RailPane, ToolPane, ModsGrid, InspectorPane, ChangedHint, UndoButton, CacheHint }) part.IsEnabled = false;
        BusyBar.Visibility = Visibility.Visible;
        using var source = cancellable ? new CancellationTokenSource() : null;
        cancellation = source;
        CancelButton.IsEnabled = true;
        CancelButton.Visibility = cancellable ? Visibility.Visible : Visibility.Collapsed;
        try { await action(); }
        catch (OperationCanceledException) when (source?.IsCancellationRequested == true)
        { if (cleanCancelledImport) await Task.Run(() => lib.Compact()); feedback = "Operation cancelled. Previously saved changes are in your library."; }
        catch (Exception ex) { Notice(ex.Message, "MHW Mod Manager"); }
        finally
        {
            busy = false; cancellation = null; BusyBar.Visibility = CancelButton.Visibility = Visibility.Collapsed;
            foreach (var part in new UIElement[] { RailPane, ToolPane, ModsGrid, InspectorPane, ChangedHint, UndoButton, CacheHint }) part.IsEnabled = true;
            Refresh(focusAfterRun ?? (ModsGrid.SelectedItem as Row)?.Package.Id);
        }
    }
    void GameClick(object sender, RoutedEventArgs e)
    {
        var p = Folder("Choose Monster Hunter World", lib.State.Game);
        if (p != null) _ = Run(() => { lib.SetGame(p); return Task.CompletedTask; });
    }
    void LaunchClick(object sender, RoutedEventArgs e) => _ = Run(() =>
    {
        if (GameReady())
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(UEManager.Core.Stores.SteamLibrary.LaunchUri("582010")) { UseShellExecute = true });
            lib.BookmarkLaunch();
        }
        return Task.CompletedTask;
    });
    bool GameReady()
    {
        if (File.Exists(Path.Combine(lib.State.Game, "MonsterHunterWorld.exe")) && lib.State.Game != "") return true;
        var p = Folder("Choose the folder containing MonsterHunterWorld.exe");
        if (p == null) return false;
        lib.SetGame(p); return true;
    }
    void AboutClick(object sender, RoutedEventArgs e) => Notice("MHW Mod Manager\nModified project based on UE MM by KintaroModding and contributors\nhttps://github.com/KintaroModding/uemodmanager\n\nLicense and contributor notices are beside the executable.\nEdited files are preserved under Data\\Recovered.", "About");
    void ImportClick(object sender, RoutedEventArgs e) => _ = Import(Files(true));
    void FolderClick(object sender, RoutedEventArgs e) { var p = Folder("Choose an unpacked mod folder or legacy cache"); if (p != null) _ = HandleInputs([p]); }
    string[]? dragFiles;
    string? dragHint;
    void OnDragOver(object sender, DragEventArgs e)
    {
        if (!busy && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            if (dragFiles == null || !files.SequenceEqual(dragFiles, Paths.CI)) { dragFiles = files; dragHint = DropInput.Hint(files); }
            DropLabel.Text = dragHint ?? "";
            DropOverlay.Visibility = dragHint == null ? Visibility.Collapsed : Visibility.Visible;
            e.Effects = dragHint == null ? DragDropEffects.None : DragDropEffects.Copy;
        }
        else e.Effects = DragDropEffects.None;
        e.Handled = true;
    }
    void OnDragLeave(object sender, DragEventArgs e)
    {
        var point = e.GetPosition(this);
        if (point.X <= 0 || point.Y <= 0 || point.X >= ActualWidth - 1 || point.Y >= ActualHeight - 1 || !IsMouseOver)
            DropOverlay.Visibility = Visibility.Collapsed;
    }
    async void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed; dragFiles = null; e.Handled = true;
        if (busy || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        await HandleInputs(files);
    }
    internal async Task HandleInputs(string[] files)
    {
        var packages = new List<string>();
        foreach (var path in files.Distinct(Paths.CI))
        {
            switch (DropInput.Kind(path))
            {
                case InputKind.Package: packages.Add(path); break;
                case InputKind.Loadout: await RestoreFile(path); break;
                case InputKind.Legacy: await Migrate(DropInput.Cache(path)!); break;
                case InputKind.Game: await Run(() => { lib.SetGame(Directory.Exists(path) ? path : Path.GetDirectoryName(path)!); return Task.CompletedTask; }); break;
                default: feedback = "Unsupported input: " + Path.GetFileName(path); StatusText.Text = feedback; break;
            }
        }
        await Import(packages.ToArray());
    }
    async Task Import(string[] files)
    {
        if (files.Length == 0) return;
        await Run(async () =>
        {
            if (!GameReady()) return;
            var outcomes = new List<string>();
            var created = new HashSet<string>();
            foreach (var file in files.Distinct(Paths.CI))
            {
                ImportToken.ThrowIfCancellationRequested();
                try
                {
                    StatusText.Text = "Reading " + Path.GetFileName(file);
                    var info = new FileInfo(file);
                    if (info.Exists && Paths.CI.Equals(lib.Placement(info.FullName), info.FullName) &&
                        lib.State.Imports.GetValueOrDefault(info.FullName) == info.Length + "-" + info.LastWriteTimeUtc.Ticks &&
                        lib.State.Mods.FirstOrDefault(x => Paths.CI.Equals(x.Source, info.FullName)) is Mod indexed &&
                        lib.State.Mods.Count(x => Paths.CI.Equals(x.Source, info.FullName)) == 1)
                    { outcomes.Add(indexed.Name + " · already in library"); Reveal(indexed.Id); continue; }
                    var archiveStamp = info.Exists ? Library.Stamp(info.FullName) : null;
                    var choices = await Task.Run(() => lib.Inspect(file, ImportToken, created));
                    ImportToken.ThrowIfCancellationRequested();
                    var m = Choose(choices);
                    if (m == null) continue;
                    var duplicate = lib.FindDuplicate(m);
                    if (duplicate != null)
                    {
                        var destination = archiveStamp != null ? lib.Placement(info.FullName) : m.Source;
                        var relocate = archiveStamp != null && Paths.CI.Equals(duplicate.Source, info.FullName) && !Paths.CI.Equals(destination, info.FullName);
                        if (relocate && Review("Move indexed archive", duplicate.Name, $"Move this library archive to:\n{destination}", "Move archive"))
                        {
                            await Task.Run(() => lib.PlaceAndAdopt(duplicate, destination, archiveStamp!, choices.Count == 1, alreadyIndexed: true));
                            outcomes.Add(duplicate.Name + " · moved to cache");
                        }
                        else outcomes.Add(duplicate.Name + " · already in library");
                        Reveal(duplicate.Id);
                        continue;
                    }
                    if (archiveStamp != null && lib.RelatedVersions(m) is { Count: > 0 } related)
                    {
                        var versions = new ComboBox { VerticalAlignment=VerticalAlignment.Top };
                        versions.Items.Add("Add as a separate mod");
                        foreach (var v in related) versions.Items.Add("Compare with " + v.Name + " · " + Path.GetFileName(v.Source));
                        versions.SelectedIndex = 0;
                        if (!Dialog("Add or update · " + m.Name,versions,"Continue")) continue;
                        if (versions.SelectedIndex > 0)
                        {
                            var old = related[versions.SelectedIndex-1];
                            if (await ReviewReplacement(old,m,archiveStamp,choices.Count==1)) outcomes.Add(old.Name + " · archive replaced");
                            continue;
                        }
                    }
                    var notes = new List<string>();
                    await Task.Run(() => lib.Match([m], notes, _ => { }, ImportToken));
                    ImportToken.ThrowIfCancellationRequested();
                    var target = info.Exists ? lib.Placement(info.FullName) : m.Source;
                    var moving = info.Exists && !Paths.CI.Equals(target, info.FullName);
                    var placement = moving ? $"Move archive to:\n{target}\n\n" : "";
                    if (!Review("Add to library", m.Name + $"\n{m.Active.Count}/{m.Count} files already match and can be adopted.",
                        placement + string.Join("\n", notes.Concat(m.Files.Select(f => (m.Active.Contains(f.Path) ? "Adopt   " : "Store   ") + f.Path))),
                        moving ? "Move and add" : "Add package")) continue;
                    if (archiveStamp != null) await Task.Run(() => lib.PlaceAndAdopt(m, target, archiveStamp, choices.Count == 1));
                    else await Task.Run(() => lib.Adopt(new([m], [], new(Paths.CI))));
                    Reveal(m.Id);
                    outcomes.Add(m.Name + " · added");
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
                { outcomes.Add(Path.GetFileName(file) + " · " + ex.Message); }
            }
            if (created.Count > 0) await Task.Run(() => lib.Compact(created));
            if (outcomes.Count > 1) Review("Import results", $"{outcomes.Count} package results", string.Join("\n", outcomes), "Done");
            feedback = outcomes.Count == 1 ? outcomes[0] : $"{outcomes.Count} package results";
        }, cancellable: true);
    }
    Mod? Choose(List<Mod> mods)
    {
        if (mods.Count == 1) return mods[0];
        var list = new ListBox { ItemsSource = mods, DisplayMemberPath = "Name", SelectedIndex = 0, MinHeight = 100 };
        return Dialog("Choose package variant", list, "Use variant") ? list.SelectedItem as Mod : null;
    }
    async void MigrateClick(object sender, RoutedEventArgs e)
    {
        var p = Folder("Choose the old manager's ModsCache folder", @"D:\games\MHW\ModManagerData\ModsCache");
        if (p == null) return;
        await Migrate(p);
    }
    Task Migrate(string p) => Run(async () =>
        {
            if (!GameReady()) return;
            var prog = new Progress<string>(s => StatusText.Text = s);
            var result = await Task.Run(() => lib.Prepare(p, ((IProgress<string>)prog).Report, ImportToken));
            ImportToken.ThrowIfCancellationRequested();
            var lines = result.Messages.Concat(result.Mods.Select(m => $"{m.Status,-8} {m.Active.Count}/{m.Count}    {m.Name}"));
            if (Review("Migrate cache", $"{result.Mods.Count} new entries. Adopt exact matches and keep the other files available in the library.", string.Join("\n", lines), "Save migration"))
            {
                await Task.Run(() =>
                {
                    lib.Adopt(result);
                    var db = Path.Combine(Path.GetDirectoryName(p)!, "mods.db");
                    if (File.Exists(db)) lib.ImportLegacyInfo(db);
                });
                feedback = $"Migration complete · {result.Mods.Count} new entries";
            }
            await Task.Run(() => lib.Compact());
        }, cancellable: true);
    void ActionClick(object sender, RoutedEventArgs e)
    {
        var action = (string)((FrameworkElement)sender).Tag;
        if (ModsGrid.SelectedItems.Count > 1 && action is "enable" or "disable") _ = BatchAction(action == "enable");
        else if (ModsGrid.SelectedItem is Row row) _ = PerformAction(row,action);
    }
    Task PerformAction(Row row, string action)
    {
        return Run(async () =>
        {
            if (!GameReady()) return;
            var next = lib.Copy(); var i = next.Mods.FindIndex(x => x.Id == row.Package.Id); var mod = next.Mods[i];
            List<Payload> removeMatching = [];
            switch (action)
            {
                case "recycle":
                    var stamp = lib.RecycleStamp(mod);
                    mod.Active.Clear();
                    var uninstall = await Task.Run(() => lib.Preview(next));
                    var legacyFiles = await Task.Run(() => lib.MatchingUnowned(mod, mod.Files.Select(f => f.Path)));
                    uninstall.AddRange(legacyFiles.Select(f => new Impact(f.Path, "Remove matching unmanaged file")));
                    if (!ReviewDeployment("Uninstall and recycle archive", mod.Name, uninstall, "Uninstall and recycle", "Move to the Windows Recycle Bin\n" + mod.Source)) return;
                    StatusText.Text = "Uninstalling " + mod.Name + "…";
                    if (row.Package.Active.Count != 0 || legacyFiles.Count != 0)
                        await Task.Run(() => lib.Apply(next, legacyFiles));
                    try { lib.RecycleDisabledMod(mod.Id, stamp); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
                    {
                        throw new IOException("The mod is disabled and its library entry was kept. " +
                            (File.Exists(mod.Source) ? "The archive remains at its source. You can retry." :
                            "Check the Recycle Bin, then use Remove from library to finish.") + "\n\n" + ex.Message, ex);
                    }
                    feedback = mod.Name + " uninstalled · archive moved to the Recycle Bin";
                    await Task.Run(() => lib.Compact());
                    return;
                case "adopt":
                    var priorCount = mod.Active.Count;
                    var reviewNotes = new List<string>();
                    await Task.Run(() => lib.Match([mod], reviewNotes, _ => { }));
                    var newlyMatched = mod.Active.Skip(priorCount).ToList();
                    if (newlyMatched.Count == 0) { Notice("There are no additional unowned files matching this package.", "Adopt matches"); return; }
                    if (!Review("Adopt matching files", $"Assign {newlyMatched.Count} existing files to {mod.Name}? Disabling the mod will remove its adopted files.", string.Join("\n", newlyMatched), "Adopt")) return;
                    foreach (var path in newlyMatched) next.Originals.TryAdd(path, null);
                    lib.Save(next); return;
                case "installFiles":
                case "uninstallFiles":
                    var chosen = tree?.Selected().Select(f => f.Path).ToArray() ?? [];
                    if (chosen.Length == 0) { Notice("Check one or more files or folders in the package tree.", "Package files"); return; }
                    Inventory.Select(mod, chosen, action == "installFiles", prefs.IgnoreRoot);
                    if (action == "installFiles" && chosen.Intersect(Inventory.EligiblePaths(mod,prefs.IgnoreRoot),Paths.CI).Any()) Library.DeactivateAlternatives(next,mod);
                    if (action == "uninstallFiles") removeMatching = await Task.Run(() => lib.MatchingUnowned(mod, chosen));
                    break;
                case "enable":
                    Library.SelectVariant(next,mod,prefs.IgnoreRoot); break;
                case "disable":
                    Inventory.Select(mod, mod.Files.Select(f => f.Path), false, prefs.IgnoreRoot); break;
                case "higher": if (i == next.Mods.Count - 1) return; next.Mods.RemoveAt(i); next.Mods.Insert(i + 1, mod); break;
                case "lower": if (i == 0) return; next.Mods.RemoveAt(i); next.Mods.Insert(i - 1, mod); break;
                case "remove": next.Mods.RemoveAt(i); next.Imports.Remove(mod.Source); break;
                case "rename":
                    var input = new TextBox { Text = mod.Name, Padding = new Thickness(6) };
                    if (!Dialog("Rename mod", input, "Save") || string.IsNullOrWhiteSpace(input.Text)) return;
                    mod.Name = input.Text.Trim(); lib.Save(next); return;
                case "replace":
                    var files = Files(false); if (files.Length == 0) return;
                    var stampBefore = Library.Stamp(files[0]);
                    var created = new HashSet<string>();
                    try
                    {
                        var options = await Task.Run(() => lib.Inspect(files[0],created:created));
                        var picked = Choose(options);
                        if (picked != null) await ReviewReplacement(mod,picked,stampBefore,options.Count == 1);
                    }
                    finally { await Task.Run(() => lib.Compact(created)); }
                    return;
            }
            var changes = await Task.Run(() => lib.Preview(next));
            if (action is ("enable" or "installFiles") && mod.Family.Length > 0) changes = await Task.Run(() => lib.ReviewSelections(next));
            changes.AddRange(removeMatching.Select(f => new Impact(f.Path, "Remove matching unmanaged file")));
            if (action is "installFiles" or "uninstallFiles")
            {
                var old = row.Package.Active.ToHashSet(Paths.CI);
                var updated = mod.Active.ToHashSet(Paths.CI);
                var shown = changes.Select(c => c.Path).ToHashSet(Paths.CI);
                foreach (var path in old.Except(updated, Paths.CI).Concat(updated.Except(old, Paths.CI)))
                    if (!shown.Contains(path))
                        changes.Add(new(path, "Update active selection only"));
                if (changes.Count == 0) { Notice("The selected files already have the requested state, or belong to another active package.", "Package files"); return; }
            }
            var verb = action switch { "enable" => "Install", "disable" => "Uninstall", "higher" => "Raise priority",
                "lower" => "Lower priority", "installFiles" => "Install selected files", "uninstallFiles" => "Uninstall selected files",
                "remove" => "Remove from library", _ => "Replace archive" };
            if (changes.Count == 0 && action is "enable" or "disable" && row.Package.Active.SequenceEqual(mod.Active, Paths.CI))
            { feedback = mod.Name + " · already in the requested state"; return; }
            var label = verb + " · " + mod.Name;
            if (!ReviewDeployment("Review changes", label, changes, "Apply")) return;
            StatusText.Text = "Applying changes…";
            await Task.Run(() => lib.Apply(next, removeMatching, action == "remove" ? null : label, activityLabel:label));
            if (action is "remove" or "replace") await Task.Run(() => lib.Compact());
            Refresh(mod.Id);
        });
    }
    bool Review(string title, string caption, string body, string ok)
    {
        var panel = new DockPanel();
        var heading = new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(heading, Dock.Top); panel.Children.Add(heading);
        panel.Children.Add(new TextBox { Text = body, IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto });
        return Dialog(title, panel, ok);
    }
    void Notice(string message, string title, Window? owner = null)
    {
        var body = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap };
        Dialog(title, new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, "OK", notice: true, owner: owner);
    }

    void ThemeWindow(Window w)
    {
        w.ThemeMode = ThemeMode;
        w.Resources.MergedDictionaries.Add(Resources.MergedDictionaries.First(d => d.Source?.OriginalString.EndsWith("ThemeControls.xaml", StringComparison.Ordinal) == true));
        w.Resources.MergedDictionaries.Add(palette);
        w.SetResourceReference(BackgroundProperty, "Panel");
        w.SetResourceReference(ForegroundProperty, "Ink");
    }

    bool Dialog(string title, UIElement content, string ok, bool notice = false, Window? owner = null)
    {
        var w = new Window { Title = title, Owner = owner ?? this, Width = notice ? 530 : 700, Height = notice ? 220 : content is TextBox ? 160 : 450, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        ThemeWindow(w);
        var layout = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(12, 5, 12, 5), IsCancel = true };
        var accept = new Button { Content = ok, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(8, 0, 0, 0), IsDefault = true };
        accept.Click += (_, _) => w.DialogResult = true;
        if (!notice) buttons.Children.Add(cancel);
        else accept.IsCancel = true;
        buttons.Children.Add(accept); DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons); layout.Children.Add(content);
        var surface = new Border { Padding = new Thickness(16), Child = layout };
        surface.SetResourceReference(Border.BackgroundProperty, "Panel");
        w.Content = surface;
        return w.ShowDialog() == true;
    }
}
