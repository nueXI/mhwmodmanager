namespace Mhw;

internal enum InputKind { Unsupported, Package, Game, Legacy, Loadout }

internal static class DropInput
{
    public static string? Cache(string path)
    {
        var folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (folder == null) return null;
        if (Paths.CI.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)), "ModsCache") && Directory.Exists(folder)) return folder;
        foreach (var candidate in new[] { Path.Combine(folder, "ModsCache"), Path.Combine(folder, "ModManagerData", "ModsCache") })
            if (Directory.Exists(candidate)) return candidate;
        return null;
    }
    public static InputKind Kind(string path)
    {
        var name = Path.GetFileName(path);
        if (Directory.Exists(path))
        {
            if (File.Exists(Path.Combine(path, "MonsterHunterWorld.exe"))) return InputKind.Game;
            if (Cache(path) != null) return InputKind.Legacy;
            return InputKind.Package;
        }
        if (!File.Exists(path)) return InputKind.Unsupported;
        if (Paths.CI.Equals(name, "MonsterHunterWorld.exe")) return InputKind.Game;
        if ((Paths.CI.Equals(name, "MHW_ModManager.exe") || Paths.CI.Equals(name, "mods.db")) && Cache(path) != null) return InputKind.Legacy;
        if (Paths.CI.Equals(name, "mods.db") || new[] { ".mhwloadout", ".mlf" }.Contains(Path.GetExtension(path), Paths.CI)) return InputKind.Loadout;
        return Packages.Supported(path) ? InputKind.Package : InputKind.Unsupported;
    }
    public static string? Hint(string[] paths)
    {
        if (paths.Length == 1) return Kind(paths[0]) switch
        {
            InputKind.Game => "Connect game installation",
            InputKind.Legacy => "Migrate legacy library",
            InputKind.Loadout => "Review saved loadout",
            InputKind.Package => "Import mod package",
            _ => null
        };
        int count = paths.Count(p => Kind(p) != InputKind.Unsupported);
        return count == 0 ? null : $"Review {count} items";
    }
}
