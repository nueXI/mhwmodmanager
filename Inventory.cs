using System.ComponentModel;

namespace Mhw;

internal record DiskFile(long Size, long Modified, string? Hash)
{
    public static DiskFile Read(string path, DiskFile? cached, string? knownHash = null)
    {
        var file = new FileInfo(path);
        if (!file.Exists) return new(-1, 0, null);
        if (knownHash == null && cached?.Size == file.Length && cached.Modified == file.LastWriteTimeUtc.Ticks) return cached;
        return new(file.Length, file.LastWriteTimeUtc.Ticks, knownHash ?? Paths.Digest(path));
    }
}

internal static class Inventory
{
    public static void Scan(LibraryState state, IEnumerable<Payload> files)
    {
        foreach (var file in files.DistinctBy(f => f.Path, Paths.CI))
            state.Disk[file.Path] = DiskFile.Read(Paths.Target(state.Game, file.Path), state.Disk.GetValueOrDefault(file.Path));
    }
    public static void Metadata(Mod mod)
    {
        var file = new FileInfo(mod.Source);
        mod.ArchiveSize = file.Exists ? file.Length : mod.Files.Sum(f => f.Size);
        mod.Created = file.Exists ? file.CreationTime : Directory.Exists(mod.Source) ? Directory.GetCreationTime(mod.Source) : null;
        mod.Category = Path.GetFileName(Path.GetDirectoryName(mod.Source)) ?? "";
    }
    public static string Status(Mod mod, Dictionary<string, DiskFile> disk)
    {
        int matches = 0;
        bool conflict = false;
        foreach (var file in mod.Files)
        {
            if (!disk.TryGetValue(file.Path, out var actual)) return "Unchecked";
            if (actual.Hash == null) continue;
            if (actual.Hash != file.Hash) conflict = true;
            else matches++;
        }
        return matches == mod.Count ? "Installed" : matches == 0 ? "Not installed" : conflict ? "Conflicting" : "Partial";
    }
    static bool NativeSubfolders(Mod mod) => mod.Files.Any(f => f.Path.StartsWith("nativePC/", StringComparison.OrdinalIgnoreCase) && f.Path.IndexOf('/', 9) >= 0);
    static bool Eligible(string path, bool ignoreRoot, bool nativeSubfolders) => !ignoreRoot ||
        (path.StartsWith("nativePC/", StringComparison.OrdinalIgnoreCase) && (!nativeSubfolders || path.IndexOf('/', 9) >= 0));
    public static HashSet<string> EligiblePaths(Mod mod, bool ignoreRoot)
    {
        var nested = NativeSubfolders(mod);
        return mod.Files.Select(f => f.Path).Where(p => Eligible(p, ignoreRoot, nested)).ToHashSet(Paths.CI);
    }

    public static void Select(Mod mod, IEnumerable<string> paths, bool install, bool ignoreRoot)
    {
        var active = mod.Active.ToHashSet(Paths.CI);
        var eligible = EligiblePaths(mod, ignoreRoot);
        var selected = paths.Where(eligible.Contains);
        if (install) active.UnionWith(selected);
        else active.ExceptWith(selected);
        mod.Active = mod.Files.Where(f => active.Contains(f.Path)).Select(f => f.Path).ToList();
    }
    public static string Size(long size) => size >= 1048576 ? $"{size / 1048576d:N1} MB" : size >= 1024 ? $"{size / 1024d:N1} KB" : $"{size} B";
}

internal sealed class FileNode(string name, FileNode? parent = null) : INotifyPropertyChanged
{
    public string Name { get; } = name;
    public Payload? File { get; private set; }
    public List<FileNode> Children { get; } = [];
    public bool Enabled { get; private set; } = true;
    public bool Expand { get; set; }
    public string State { get; private set; } = "";
    public string DiskState { get; private set; } = "";
    bool? check = false;
    public bool? Checked
    {
        get => check;
        set
        {
            if (!Enabled) return;
            SetBranch(value == true);
            for (var up = parent; up != null; up = up.Parent) up.Aggregate();
        }
    }
    FileNode? Parent => parent;
    public event PropertyChangedEventHandler? PropertyChanged;
    void Notify(bool? value)
    {
        if (check == value) return;
        check = value;
        PropertyChanged?.Invoke(this, new(nameof(Checked)));
    }
    void SetBranch(bool value)
    {
        if (!Enabled) return;
        foreach (var child in Children) child.SetBranch(value);
        Notify(value);
    }
    void Aggregate()
    {
        var eligible = Children.Where(n => n.Enabled).ToArray();
        Enabled = eligible.Length > 0;
        Notify(eligible.All(n => n.check == false) ? false : eligible.All(n => n.check == true) ? true : null);
    }
    public IEnumerable<Payload> Selected() => File != null
        ? (Enabled && check == true ? [File] : []) : Children.SelectMany(n => n.Selected());

    public IEnumerable<FileNode> Leaves() => File == null ? Children.SelectMany(n => n.Leaves()) : [this];
    public static FileNode Build(Mod mod, LibraryState state, bool ignoreRoot, Func<Payload, bool>? filter = null, Dictionary<string,bool>? checks = null)
    {
        var root = new FileNode(filter == null ? "All files" : "Filtered files") { Expand = true };
        var eligible = Inventory.EligiblePaths(mod, ignoreRoot);
        var hasMatch = mod.Files.Any(f => eligible.Contains(f.Path) && state.Disk.GetValueOrDefault(f.Path)?.Hash == f.Hash);
        var nodes = new Dictionary<string, FileNode>(Paths.CI) { [""] = root };
        foreach (var file in mod.Files.OrderBy(f => f.Path, Paths.CI))
        {
            if (filter != null && !filter(file)) continue;
            var prefix = "";
            var item = root;
            foreach (var part in file.Path.Split('/'))
            {
                prefix = prefix == "" ? part : prefix + "/" + part;
                if (!nodes.TryGetValue(prefix, out var child))
                {
                    child = new FileNode(part, item) { Expand = filter != null || Paths.CI.Equals(prefix, "nativePC") };
                    item.Children.Add(child);
                    nodes.Add(prefix, child);
                }
                item = child;
            }
            item.File = file;
            item.Enabled = eligible.Contains(file.Path);
            var seen = state.Disk.GetValueOrDefault(file.Path);
            item.DiskState = seen == null ? "Unchecked" : seen.Hash == null ? "Not installed" : seen.Hash == file.Hash ? "Installed" : "Different";
            item.State = item.DiskState + (item.Enabled ? "" : " · ignored");
            bool selected = !hasMatch || item.DiskState == "Installed";
            if (checks != null && checks.TryGetValue(file.Path, out var previous)) selected = previous;
            item.check = item.Enabled && selected;
        }
        foreach (var item in nodes.Values.Reverse())
        {
            if (item.Children.Count == 0) continue;
            item.Aggregate();
            var first = item.Children[0].DiskState;
            item.DiskState = item.Children.All(c => c.DiskState == first) ? first :
                item.Children.Any(c => c.DiskState == "Different") ? "Different" : "Mixed";
            if (item.DiskState == "Different") item.State = "Contains differences";
            else if (item.DiskState == "Mixed") item.State = "Mixed";
        }
        if (root.Children.Count == 0) { root.State = "No matching files"; root.Enabled = false; }
        return root;
    }
}
