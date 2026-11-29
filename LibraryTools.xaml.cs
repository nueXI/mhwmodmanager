using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Mhw;

public partial class MainWindow
{
    async Task<bool> ReviewReplacement(Mod old, Mod candidate, string stamp, bool single)
    {
        var source = candidate.Source;
        if (lib.State.Mods.Any(m => m.Id != old.Id && Paths.CI.Equals(m.Source, source)) &&
            !Paths.CI.Equals(lib.Placement(source),source))
            throw new IOException("Another mod uses this source archive. Import a separate copy to replace this mod.");
        var target = lib.Placement(source);
        var next = lib.Replacement(old,candidate,target,out var differences);
        var added = differences.Where(x => x.Group.StartsWith("Added",StringComparison.Ordinal)).ToArray();
        foreach (var item in added.Where(x => lib.HasProvider(x.Path)))
            differences.Add(new(item.Path,"New shared path · current owner: " + lib.Owner(item.Path)));
        differences.AddRange(await Task.Run(() => lib.Preview(next)));
        var caption = old.Name + "\n" + Path.GetFileName(old.Source) + "  →  " + Path.GetFileName(source);
        var note = "Matching file selections carry over. Newly added files start unchecked.\nArchive destination: " + target;
        if (!Paths.CI.Equals(old.Source,target) && File.Exists(old.Source)) note += "\nPrevious archive stays at " + old.Source;
        if (!ReviewDeployment("Compare archive versions",caption,differences,"Replace archive",note)) return false;
        await Task.Run(() => lib.PlaceArchive(source,target,stamp,() =>
        {
            if (single) next.Imports[target] = Library.Stamp(target);
            lib.Apply(next,activityLabel:"Replaced archive · " + old.Name);
        }));
        Reveal(old.Id);
        feedback = "Replaced archive · " + old.Name;
        return true;
    }

    void HistoryClick(object sender,RoutedEventArgs e)
    {
        var panel = new DockPanel();
        var since = new CheckBox { Content = lib.State.LastLaunch is { } at ? "Since last game launch · " + at.ToLocalTime().ToString("g") : "Since last game launch",
            IsEnabled = lib.State.LastLaunch != null, IsChecked = lib.State.LastLaunch != null, Margin = new Thickness(0,0,0,8) };
        DockPanel.SetDock(since,Dock.Top); panel.Children.Add(since);
        var events = new ListBox { Height=130,Margin=new Thickness(0,0,0,8),DisplayMemberPath=nameof(LibraryEvent.Title) };
        DockPanel.SetDock(events,Dock.Top); panel.Children.Add(events);
        var view = new TextBox { IsReadOnly=true, TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
        panel.Children.Add(view);
        events.SelectionChanged += (_,_) =>
        {
            if (events.SelectedItem is not LibraryEvent item) { view.Clear(); return; }
            view.Text = item.Total == 0 ? item.Action : string.Join("\n",item.Details) +
                (item.Total > item.Details.Count ? $"\n… {item.Total-item.Details.Count} further changes" : "");
        };
        void Populate()
        {
            events.ItemsSource = lib.State.History.Where(h => since.IsChecked != true || h.Time >= lib.State.LastLaunch).ToArray();
            if (events.Items.Count > 0) events.SelectedIndex=0;
            else view.Text = since.IsChecked == true ? "No recorded changes since launch." : "Your next library changes will appear here.";
        }
        since.Checked += (_,_) => Populate(); since.Unchecked += (_,_) => Populate();
        Populate(); Dialog("Library activity",panel,"Done");
    }

    void HealthClick(object sender,RoutedEventArgs e) => _ = Run(async () =>
    {
        if (!GameReady()) return;
        StatusText.Text = "Checking archive sources and game files…";
        var findings = await Task.Run(() => lib.Audit(ImportToken));
        while (true)
        {
            var panel = new DockPanel();
            var header = new TextBlock { Text = findings.Count == 0 ? "No missing sources, changed deployments or unmanaged nativePC files found." :
                $"{findings.Count:N0} findings. Select a missing archive to locate it, or select a mod’s game file to open its library entry.",
                TextWrapping = TextWrapping.Wrap,Margin = new Thickness(0,0,0,8) };
            DockPanel.SetDock(header,Dock.Top); panel.Children.Add(header);
            var list = new ListBox { ItemsSource = findings, SelectedIndex = findings.Count > 0 ? 0 : -1 };
            panel.Children.Add(list);
            if (!Dialog("Library health check",panel,findings.Count == 0 ? "Done" : "Open selected") ||
                list.SelectedItem is not HealthFinding finding || finding.ModId == null) return;
            if (finding.Kind != "Missing source" || !Packages.Supported(finding.Path)) { Reveal(finding.ModId); return; }
            var picker = new OpenFileDialog { Filter = "Mod archives|*.zip;*.rar;*.7z",Title = "Locate " + Path.GetFileName(finding.Path) };
            if (picker.ShowDialog(this) != true) continue;
            try { await Task.Run(() => lib.Relink(finding.ModId,picker.FileName,ImportToken)); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            { MessageBox.Show(this,ex.Message,"Could not relink archive"); continue; }
            findings.RemoveAll(f => f.Kind == "Missing source" && Paths.CI.Equals(f.Path,finding.Path));
            feedback = "Verified and relinked " + Path.GetFileName(picker.FileName);
        }
    },cancellable:true,cleanCancelledImport:false);

    static BitmapImage ReadPreview(string file,int width)
    {
        using var input = File.OpenRead(file);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = width;
        bitmap.StreamSource = input;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    void ShowPreview(Mod? mod)
    {
        PreviewImage.Source = null;
        if (mod?.PreviewHash is string hash)
        {
            try { PreviewImage.Source = ReadPreview(lib.Vault.Blob(hash),320); }
            catch (Exception ex) when (ex is IOException or NotSupportedException or FormatException)
            { PreviewImage.ToolTip = ex.Message; }
        }
        PreviewImage.Visibility = PreviewImage.Source == null ? Visibility.Collapsed : Visibility.Visible;
    }

    void EditNotes(object sender,RoutedEventArgs e)
    {
        if (ModsGrid.SelectedItem is not Row row || busy) return;
        _ = Run(() =>
        {
            var mod = row.Package;
            var panel = new DockPanel();
            var tools = new StackPanel { Orientation = Orientation.Horizontal };
            var attach = new Button { Content = "Choose screenshot…" };
            var clear = new Button { Content = "Remove screenshot", Margin=new Thickness(8,0,0,0) };
            tools.Children.Add(attach); tools.Children.Add(clear);
            DockPanel.SetDock(tools,Dock.Top); panel.Children.Add(tools);
            var preview = new Image { Height=135,Margin=new Thickness(0,8,0,8),Source=PreviewImage.Source,Stretch=Stretch.Uniform };
            DockPanel.SetDock(preview,Dock.Top); panel.Children.Add(preview);
            var notes = new TextBox { Text = mod.Notes,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
            panel.Children.Add(notes);
            bool changed = false;
            attach.Click += (_,_) =>
            {
                var picker = new OpenFileDialog { Filter = "Screenshots|*.png;*.jpg;*.jpeg;*.bmp",Title="Choose a mod screenshot" };
                if (picker.ShowDialog(Window.GetWindow(attach)) != true) return;
                try { preview.Source=ReadPreview(picker.FileName,1280); changed=true; }
                catch (Exception ex) { MessageBox.Show(Window.GetWindow(attach),ex.Message,"Could not read screenshot"); }
            };
            clear.Click += (_,_) => { preview.Source=null; changed=true; };
            if (Dialog("Notes and screenshot · " + mod.Name,panel,"Save"))
            {
                var next = lib.Copy();
                var edited = next.Mods.Single(m=>m.Id==mod.Id);
                edited.Notes = notes.Text.Trim();
                if (changed)
                {
                    edited.PreviewHash = null;
                    if (preview.Source is BitmapSource bitmap)
                    {
                        edited.PreviewHash = StorePreview(lib.Vault,bitmap);
                    }
                }
                lib.Save(next);
                if (changed && mod.PreviewHash is string old) lib.Compact(new HashSet<string> {old});
            }
            return Task.CompletedTask;
        });
    }

    internal static string StorePreview(Vault vault,BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var encoded = new MemoryStream();
        encoder.Save(encoded);
        encoded.Position = 0;
        return vault.Store("preview.png",encoded.CopyTo).Hash;
    }
}

