using System.Windows;
using System.Windows.Controls;

namespace Mhw;

public partial class MainWindow
{
    CacheWatcher? cacheWatcher;
    HashSet<string> indexedArchives = new(Paths.CI);
    string[] arrivals = [];
    void SyncCache()
    {
        indexedArchives = lib.State.Mods.Select(m => m.Source).ToHashSet(Paths.CI);
        var folder = lib.CacheFolder;
        if (cacheWatcher != null && Paths.CI.Equals(cacheWatcher.Folder, folder)) return;
        cacheWatcher?.Dispose();
        cacheWatcher = null;
        try { cacheWatcher = new CacheWatcher(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { feedback = "Archive detection unavailable · " + ex.Message; }
    }
    void PollCache()
    {
        arrivals = cacheWatcher?.Poll(indexedArchives) ?? [];
        CacheHint.Visibility = arrivals.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        CacheHint.Content = arrivals.Length == 1 ? "1 new archive · Review" : $"{arrivals.Length} new archives · Review";
        CacheHint.ToolTip = cacheWatcher?.Folder;
    }
    async void ReviewCache(object sender, RoutedEventArgs args)
    {
        if (busy) return;
        var pending = arrivals;
        cacheWatcher?.Dismiss(pending);
        await Import(pending);
        PollCache();
    }
    void OpenShared(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string id } && !busy) Reveal(id);
    }
    readonly Dictionary<string,bool> fileChecks = new(Paths.CI);
    void FilterTree(object sender, RoutedEventArgs args)
    {
        if (tree != null)
            foreach (var leaf in tree.Leaves()) fileChecks[leaf.File!.Path] = leaf.Checked == true;
        ShowDetails(preserveChecks: true);
    }
    void ToggleDeployment(object sender, RoutedEventArgs args)
    {
        if (sender is not CheckBox { DataContext: Row row } || busy) return;
        ModsGrid.SelectedItem = row;
        _ = PerformAction(row, row.Deployed ? "disable" : "enable");
    }
    async void UndoClick(object sender, RoutedEventArgs args)
    {
        await Run(async () =>
        {
            if (lib.State.Undo is not { } undo) return;
            var review = await Task.Run(lib.ReviewUndo);
            var external = review.External.ToHashSet(Paths.CI);
            var impacts = review.Changes.Select(c => new Impact(c.Path, external.Contains(c.Path)
                ? "Changed since deployment · review before undo" : c.After == null ? "Remove" : "Restore previous file")).ToList();
            if (!ReviewDeployment("Undo deployment", undo.Label, impacts, "Undo deployment",
                "Restore the previous file selections and priority order." + (external.Count == 0 ? "" :
                "\nCurrent copies of externally edited files will be saved under Data/Recovered before restoration."))) return;
            await Task.Run(() => lib.Undo(review));
            feedback = "Undid " + undo.Label;
        });
    }

    bool ReviewDeployment(string title, string caption, IReadOnlyList<Impact> changes, string accept, string? note = null)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = caption, FontWeight = FontWeights.SemiBold, FontSize = 16, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(note))
            content.Children.Add(new TextBlock { Text = note, Margin = new Thickness(0,8,0,6), TextWrapping = TextWrapping.Wrap });
        if (changes.Count == 0)
            content.Children.Add(new TextBlock { Text = "Library settings only · no game files to change.", Margin = new Thickness(0,8,0,0) });
        foreach (var group in changes.GroupBy(c => c.Group))
        {
            var paths = group.Select(c => c.Path).Order(Paths.CI).ToArray();
            var expander = new Expander { Header = $"{group.Key}   ·   {paths.Length:N0}", Margin = new Thickness(0,5,0,0) };
            expander.Expanded += (_, _) => expander.Content ??= new TextBox { Text = string.Join("\n",paths),
                IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(8,4,8,4) };
            content.Children.Add(expander);
        }
        return Dialog(title, new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, accept);
    }
}
