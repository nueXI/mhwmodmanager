using System.IO.Compression;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Mhw;

internal static class LibraryToolsChecks
{
    public static void Run(string root)
    {
        var game = Directory.CreateDirectory(Path.Combine(root,"game")).FullName;
        File.WriteAllText(Path.Combine(game,"MonsterHunterWorld.exe"),"fixture");
        var cache = Directory.CreateDirectory(Path.Combine(root,"ModsCache")).FullName;
        var inbox = Directory.CreateDirectory(Path.Combine(root,"inbox")).FullName;
        var data = Path.Combine(root,"data");
        const string blade = "nativePC/wp/swo001/base.tex";
        const string oldOption = "nativePC/wp/swo001/old.tex";
        const string newOption = "nativePC/wp/swo001/new.tex";
        const string accessory = "nativePC/vfx/glow.tex";

        static string Archive(string folder,string name,params (string Path,string Text)[] files)
        {
            var file = Path.Combine(folder,name + ".zip");
            using var zip = ZipFile.Open(file,ZipArchiveMode.Create);
            foreach (var entry in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(entry.Path).Open());
                writer.Write(entry.Text);
            }
            return file;
        }

        static void Check(bool value,string message)
        {
            if (!value) throw new Exception(message);
        }

        string id, preview;
        using (var lib = new Library(data))
        {
            lib.SetGame(game);
            var first = Archive(cache,"Blade_v1",(blade,"steel"),(oldOption,"old"));
            var rival = Archive(cache,"Obsidian",(blade,"obsidian"));
            var effects = Archive(cache,"Glow",(accessory,"aura"));
            var mods = new[]{first,rival,effects}.Select(path=>lib.Inspect(path).Single()).ToList();
            lib.Adopt(new(mods,[],new(Paths.CI),cache));
            id = mods[0].Id;
            var rivalId = mods[1].Id;
            var glowId = mods[2].Id;
            lib.Organize([id,rivalId],["blades"],[],true,"Sword skins");
            lib.Apply(lib.Batch([rivalId,glowId],true,false),undoLabel:"Enable two mods");
            var switchTo = lib.Batch([id],true,false);
            Check(lib.ReviewSelections(switchTo).Any(c=>c.Group.Contains("Deselect") && c.Path==blade),"Variant review missed disabled member");
            lib.Apply(switchTo,undoLabel:"Switch skin");
            Check(File.ReadAllText(Paths.Target(game,blade))=="steel" && File.ReadAllText(Paths.Target(game,accessory))=="aura","Variant switch changed the companion");
            try { lib.Batch([id,rivalId],true,false); throw new Exception("Ambiguous batch"); } catch (IOException) { }
            lib.BookmarkLaunch();
            var notes = lib.Copy();
            var annotated = notes.Mods.Single(m=>m.Id==id);
            annotated.Name = "My sword";
            annotated.Notes = "Pairs with Glow";
            var bitmap = BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,new byte[]{30,40,50,255},4);
            annotated.PreviewHash = preview = MainWindow.StorePreview(lib.Vault,bitmap);
            lib.Save(notes);
            var external = Archive(inbox,"Blade_v2",(blade,"silver"),(newOption,"effect"));
            var newer = lib.Inspect(external).Single();
            var old = lib.State.Mods.Single(m=>m.Id==id);
            Check(lib.RelatedVersions(newer)[0].Id==id,"Version suggestion");
            var target = lib.Placement(external);
            var next = lib.Replacement(old,newer,target,out var changes);
            Check(changes.Count==3 && changes.Any(c=>c.Path==newOption && c.Group.StartsWith("Added")) &&
                changes.Any(c=>c.Path==oldOption && c.Group.StartsWith("Removed")) &&
                changes.Any(c=>c.Path==blade && c.Group.StartsWith("Changed")),"Archive diff");
            Check(File.Exists(external) && !File.Exists(target) && lib.State.Mods[0].Source==first,"Preview touched library or archive");
            lib.PlaceArchive(external,target,Library.Stamp(external),() =>
            {
                next.Imports[target]=Library.Stamp(target);
                lib.Apply(next,activityLabel:"Replaced archive · My sword");
            });
            var updated = lib.State.Mods.Single(m=>m.Id==id);
            Check(updated.Active.SequenceEqual([blade]) && updated.Name=="My sword" && updated.Favorite && updated.Family=="Sword skins" &&
                  updated.AddedAt==old.AddedAt && updated.PreviewHash==preview && updated.Notes=="Pairs with Glow","Update lost selection or metadata");
            Check(!File.Exists(external) && File.Exists(first) && File.ReadAllText(Paths.Target(game,blade))=="silver" &&
                !File.Exists(Paths.Target(game,oldOption)) && !File.Exists(Paths.Target(game,newOption)),"Archive placement or replacement deployment");
            lib.Compact();
            Check(File.Exists(lib.Vault.Blob(preview)),"Preview removed by compaction");
            var moved = Path.Combine(inbox,"renamed.zip");
            File.Move(target,moved);
            File.WriteAllText(Paths.Target(game,blade),"external edit");
            File.Delete(Paths.Target(game,accessory));
            File.WriteAllText(Paths.Target(game,newOption),"manual file");
            var issues = lib.Audit(default);
            Check(issues.Any(f=>f.Kind=="Missing source" && f.ModId==id) &&
                issues.Any(f=>f.Kind=="Changed deployed file" && f.Path==blade) &&
                issues.Any(f=>f.Kind=="Missing deployed file" && f.Path==accessory) &&
                issues.Any(f=>f.Kind=="Unmanaged game file" && f.Path==newOption),"Health audit");
            try { lib.Relink(id,first,default); throw new Exception("Different payload accepted"); } catch(IOException) { }
            Check(lib.State.Mods[0].Source==target,"Failed relink changed library");
            lib.Relink(id,moved,default);
            Check(!lib.Audit(default).Any(f=>f.Kind=="Missing source") && File.ReadAllText(Paths.Target(game,blade))=="external edit","Relink modified the game");
        }
        using var reopened = new Library(data);
        Check(reopened.State.LastLaunch!=null && reopened.State.History.Any(h=>h.Time>=reopened.State.LastLaunch &&
            h.Action.Contains("Replaced archive") && h.Details.Any(d=>d.Contains(blade))),"Activity or launch bookmark lost");
        var window = new MainWindow(reopened) { ShowActivated=false,ShowInTaskbar=false,Opacity=0 };
        window.Show();
        window.Dispatcher.Invoke(() => { },System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        window.ModsGrid.SelectedItem = window.ModsGrid.Items.OfType<Row>().Single(r=>r.Package.Id==id);
        Check(window.PreviewImage.Source!=null && window.DetailsBox.Text.Contains("Pairs with Glow"),"Inspector screenshot or notes");
        var sample = reopened.State.Mods.Single(m => m.Id == id);
        var disk = reopened.Copy();
        disk.Disk[sample.Files[0].Path] = new(1, 1, "different");
        window.FilesTree.ItemsSource = new[] { FileNode.Build(sample, disk, false) };
        static System.Windows.Controls.TextBlock? FindAnnotation(System.Windows.DependencyObject parent)
        {
            if (parent is System.Windows.Controls.TextBlock { Text: "Contains differences" } label) return label;
            for (int i=0; i<VisualTreeHelper.GetChildrenCount(parent); i++)
                if (FindAnnotation(VisualTreeHelper.GetChild(parent,i)) is { } found) return found;
            return null;
        }
        foreach (var dark in new[] { true, false, true })
        {
            window.DarkMode.IsChecked = dark;
            window.UpdateLayout();
            var annotation = FindAnnotation(window.FilesTree);
            Check(annotation?.Foreground == window.FindResource("Muted") && annotation.Opacity == 1,
                "Archive status contrast after theme switch");
            var surface = (SolidColorBrush)window.FindResource("Panel");
            Check(surface.IsFrozen && surface.Color.ToString() == (dark ? "#FF161618" : "#FFFFFFFF"),
                "Shared dialog surface must keep its color when the owner is disabled");
        }
        window.Width = 1250;
        window.UpdateLayout();
        var originalWidth = window.SidebarColumn.ActualWidth;
        static void Drag(System.Windows.Controls.GridSplitter divider, double distance)
        {
            divider.RaiseEvent(new System.Windows.Controls.Primitives.DragStartedEventArgs(0,0) { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragStartedEvent });
            divider.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(distance,0) { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
            divider.UpdateLayout();
            divider.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(distance,0,false) { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragCompletedEvent });
        }
        Drag(window.SidebarDivider,120);
        var savedWidth = window.SidebarColumn.ActualWidth;
        Check(Math.Abs(savedWidth-originalWidth-120)<1,"Sidebar drag");
        var beforeArchive = window.ArchiveColumn.ActualWidth;
        var beforeSharing = window.SharingColumn.ActualWidth;
        Drag(window.ArchiveDivider,-40);
        Check(Math.Abs(window.ArchiveColumn.ActualWidth-beforeArchive+40)<1 &&
              Math.Abs(window.SharingColumn.ActualWidth-beforeSharing)<1,"Archive divider moved the wrong panes");
        var savedArchive = window.ArchiveColumn.ActualWidth;
        Drag(window.SharingDivider,-25);
        var savedSharing = window.SharingColumn.ActualWidth;
        Check(Math.Abs(savedSharing-beforeSharing-25)<1 &&
              Math.Abs(window.ArchiveColumn.ActualWidth-savedArchive)<1,"Shared archive divider moved the wrong panes");
        window.Width=window.MinWidth;
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { },System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Check(window.LibraryColumn.ActualWidth>=window.LibraryColumn.MinWidth && window.SidebarColumn.ActualWidth<savedWidth,
            $"Sidebar minimum workspace (window {window.ActualWidth}, grid {window.WorkspaceGrid.ActualWidth}, sidebar {window.SidebarColumn.ActualWidth}, main {window.LibraryColumn.ActualWidth})");
        window.Close();
        var restarted = new MainWindow(reopened) { Width=1250,ShowActivated=false,ShowInTaskbar=false,Opacity=0 };
        restarted.Show();
        restarted.UpdateLayout();
        Check(Math.Abs(restarted.SidebarColumn.ActualWidth-savedWidth)<1,"Saved sidebar width after restart");
        Check(Math.Abs(restarted.ArchiveColumn.ActualWidth-savedArchive)<1 &&
              Math.Abs(restarted.SharingColumn.ActualWidth-savedSharing)<1,"Inspector proportions after resize and restart");
        restarted.Close();
    }
}

