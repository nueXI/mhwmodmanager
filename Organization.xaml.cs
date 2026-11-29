using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Mhw;

public partial class MainWindow
{
    string? organizationRevision;
    string? selectedTag;
    void SyncOrganization()
    {
        if (organizationRevision == lib.State.Revision) return;
        organizationRevision = lib.State.Revision;
        if (selectedTag != null && !lib.State.Mods.Any(m=>m.Tags.Contains(selectedTag,Paths.CI))) selectedTag=null;
        TagFilter.Content = (selectedTag ?? "All tags")+"  ▾";
        PinnedList.ItemsSource = lib.State.Pins;
        var current = lib.State.CurrentLoadout;
        ProfileStatus.Visibility = current == null ? Visibility.Collapsed : Visibility.Visible;
        ProfileStatus.Text = current == null ? "" : current.Name +
            (current.Signature == Loadouts.Signature(lib.State) ? "" : " · Modified");
    }
    void ChooseTag(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu {PlacementTarget=TagFilter,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
        var tags = lib.State.Mods.SelectMany(m=>m.Tags).Distinct(Paths.CI).Order(Paths.CI);
        foreach (var name in tags.Cast<string?>().Prepend(null))
        {
            var item=new MenuItem {Header=name ?? "All tags",IsCheckable=true,IsChecked=Paths.CI.Equals(selectedTag,name)};
            item.Click+=(_,_)=>{selectedTag=name; TagFilter.Content=(name ?? "All tags")+"  ▾"; Refresh(selectFirst:true);};
            menu.Items.Add(item);
        }
        TagFilter.ContextMenu=menu;
        menu.IsOpen=true;
    }
    string[] SelectedIds() => ModsGrid.SelectedItems.OfType<Row>().Select(r=>r.Package.Id).ToArray();

    void OrganizeSelected(object sender,RoutedEventArgs e)
    {
        var ids = SelectedIds();
        if (ids.Length == 0 || busy) return;
        _ = Run(() =>
        {
            var selected = lib.State.Mods.Where(m => ids.Contains(m.Id)).ToList();
            var panel = new StackPanel();
            void Label(string s) => panel.Children.Add(new TextBlock { Text=s,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,3) });
            Label(ids.Length == 1 ? selected[0].Name : $"{ids.Length} selected mods");
            Label("Current tags · " + string.Join(", ",selected.SelectMany(m=>m.Tags).Distinct(Paths.CI).Order(Paths.CI).DefaultIfEmpty("None")));
            Label("Add tags (comma-separated)");
            var add = new TextBox { Name="AddTags" }; panel.Children.Add(add);
            Label("Remove tags (comma-separated)");
            var remove = new TextBox { Name="RemoveTags" }; panel.Children.Add(remove);
            bool? initial = selected.All(m=>m.Favorite) ? true : selected.All(m=>!m.Favorite) ? false : null;
            var favorite = new CheckBox {Name="FavoriteChoice",Content="Favorite",Margin=new Thickness(0,12,0,0),
                IsThreeState=initial==null,IsChecked=initial,ToolTip="A mixed selection keeps each mod’s current setting"};
            panel.Children.Add(favorite);
            var group = new ComboBox { IsEditable=true,ItemsSource=lib.State.Mods.Select(m=>m.Family)
                .Where(f=>f.Length>0).Distinct(Paths.CI).Order(Paths.CI).ToArray() };
            var mixed = selected.Any(m=>!Paths.CI.Equals(m.Family,selected[0].Family));
            group.Text = mixed ? "" : selected[0].Family;
            Label(mixed ? "Variant group (mixed · leave blank to keep existing groups)" : "Variant group (optional)");
            panel.Children.Add(group);
            Label("Enabling a grouped mod with its Deploy switch disables its other variants.");
            if (Dialog("Organize mods",new ScrollViewer {Content=panel},"Save"))
                lib.Organize(ids,Library.ParseTags(add.Text),Library.ParseTags(remove.Text),favorite.IsChecked,
                    mixed && string.IsNullOrWhiteSpace(group.Text) ? null : group.Text.Trim());
            return Task.CompletedTask;
        });
    }
    Task BatchAction(bool install)
    {
        var ids = SelectedIds();
        return Run(async () =>
        {
            if (!GameReady()) return;
            var next = lib.Batch(ids,install,prefs.IgnoreRoot);
            var changes = await Task.Run(()=>lib.ReviewSelections(next));
            var label = $"{(install ? "Enable" : "Disable")} {ids.Length} mods";
            if (changes.Count == 0) { feedback="Selected mods are already in the requested state."; return; }
            if (!ReviewDeployment("Review batch",label,changes,"Apply batch")) return;
            await Task.Run(()=>lib.Apply(next,undoLabel:label));
            feedback = label + " · applied";
        });
    }
    void WinCurrent(object sender,RoutedEventArgs e)
    {
        if (ModsGrid.SelectedItem is Row row) _ = SetWinner(row.Package.Id);
    }
    void WinShared(object sender,RoutedEventArgs e)
    {
        if (sender is Button {Tag:string id}) _ = SetWinner(id);
    }
    Task SetWinner(string id) => Run(async () =>
    {
        if (!GameReady() || ModsGrid.SelectedItem is not Row row) return;
        var file = (FilesTree.SelectedItem as FileNode)?.File?.Path;
        var next = lib.ChooseWinner(row.Package.Id,id,file,prefs.IgnoreRoot);
        var chosen = next.Mods.Single(m=>m.Id==id);
        var changes = await Task.Run(()=>lib.ReviewSelections(next));
        if (changes.Count == 0) { feedback=chosen.Name+" already wins."; return; }
        var label = "Make winner · "+chosen.Name;
        string note = (file ?? "All paths shared with " + row.Name) +
            $"\n{chosen.Name} · priority {lib.State.Mods.FindIndex(m=>m.Id==id)+1} → {next.Mods.IndexOf(chosen)+1}";
        if (!ReviewDeployment("Choose conflict winner",label,changes,"Make this mod win",note)) return;
        await Task.Run(()=>lib.Apply(next,undoLabel:label));
        feedback = chosen.Name + " now wins the reviewed paths";
    });

    void PinCurrent(object sender,RoutedEventArgs e) => _ = Pin(null);
    void PinFile(object sender,RoutedEventArgs e)
    {
        var picker = new OpenFileDialog {Filter="MHW loadouts|*.mhwloadout;*.mlf;mods.db"};
        if (picker.ShowDialog(this)==true) _ = Pin(picker.FileName);
    }
    Task Pin(string? file) => Run(async () =>
    {
        var next = lib.Copy();
        var snapshotState = file == null ? next : lib.Copy();
        var notes = file == null ? [] : await Task.Run(()=>Loadouts.Restore(file,snapshotState));
        if (notes.Count>0 && !Review("Pin saved loadout","Review unmapped selections",string.Join("\n",notes),"Continue")) return;
        var nameBox = new TextBox { Name="PinName",Text=file==null ? "" : Path.GetFileNameWithoutExtension(file), Padding=new Thickness(6) };
        if (!Dialog("Name pinned loadout",nameBox,"Pin loadout") || string.IsNullOrWhiteSpace(nameBox.Text)) return;
        var name = nameBox.Text.Trim();
        var existing = next.Pins.FindIndex(p=>Paths.CI.Equals(p.Name,name));
        var pin = new PinnedLoadout(name,Loadouts.Snapshot(snapshotState));
        if (existing >= 0)
        {
            if (!Review("Replace pinned loadout", name, "Replace the saved priority order and file selections?", "Replace")) return;
            next.Pins[existing] = pin;
        }
        else next.Pins.Add(pin);
        if (file == null || Paths.CI.Equals(next.CurrentLoadout?.Name,name))
            next.CurrentLoadout = new(name,Loadouts.Signature(snapshotState));
        lib.Save(next);
    });
    void OpenPin(object sender,RoutedEventArgs e)
    {
        if (sender is Button {Tag:PinnedLoadout pin}) _ = SwitchLoadout(pin.Name,null,pin.Snapshot);
    }
    void Unpin(object sender,RoutedEventArgs e)
    {
        if (sender is not Button {Tag:string name}) return;
        _ = Run(() =>
        {
            if (Review("Unpin loadout",name,"Remove this saved shortcut and its selection snapshot?","Unpin"))
            {
                var next = lib.Copy();
                next.Pins.RemoveAll(p=>Paths.CI.Equals(p.Name,name));
                if (Paths.CI.Equals(next.CurrentLoadout?.Name,name)) next.CurrentLoadout=null;
                lib.Save(next);
            }
            return Task.CompletedTask;
        });
    }
}
