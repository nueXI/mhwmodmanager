namespace Mhw;

internal record LibraryEvent(DateTimeOffset Time, string Action, List<string> Details, int Total)
{
    public string Title => Time.ToLocalTime().ToString("g") + "   " + Action;
}
internal record HealthFinding(string Kind, string Path, string? ModId = null, string? ModName = null)
{
    public override string ToString() => Kind + " · " + (ModName == null ? "" : ModName + " · ") + Path;
}

internal sealed partial class Library
{
    static void RecordEvent(LibraryState next, string action, IEnumerable<string> details)
    {
        var lines = details.Distinct(Paths.CI).ToList();
        next.History.Insert(0, new(DateTimeOffset.UtcNow, action, lines.Take(200).ToList(), lines.Count));
        if (next.History.Count > 200) next.History.RemoveRange(200, next.History.Count - 200);
    }

    public void BookmarkLaunch()
    {
        var next = Copy();
        next.LastLaunch = DateTimeOffset.UtcNow;
        Save(next);
    }

    public LibraryState Replacement(Mod prior, Mod candidate, string target, out List<Impact> differences)
    {
        var next = Copy();
        var mod = next.Mods.Single(m => m.Id == prior.Id);
        var oldFiles = mod.Files.ToDictionary(f => f.Path, Paths.CI);
        var newPaths = candidate.Files.Select(f => f.Path).ToHashSet(Paths.CI);
        differences = [];
        foreach (var f in candidate.Files)
        {
            if (!oldFiles.TryGetValue(f.Path, out var old)) differences.Add(new(f.Path, "Added to archive · initially unchecked"));
            else if (old.Hash != f.Hash) differences.Add(new(f.Path, "Changed in archive"));
        }
        differences.AddRange(oldFiles.Keys.Where(p => !newPaths.Contains(p)).Select(p => new Impact(p, "Removed from archive")));
        var active = mod.Active.ToHashSet(Paths.CI);
        mod.Active = candidate.Files.Where(f => active.Contains(f.Path)).Select(f => f.Path).ToList();
        var stem = Path.GetFileNameWithoutExtension(mod.Source);
        if (Paths.CI.Equals(mod.Name,stem) || Paths.CI.Equals(mod.Name,stem+" · "+(mod.Group.Length==0 ? "Base" : mod.Group)))
            mod.Name = candidate.Name;
        mod.Source = target;
        mod.Group = candidate.Group;
        mod.Files = candidate.Files;
        mod.Created = candidate.Created;
        mod.ArchiveSize = candidate.ArchiveSize;
        mod.Category = Path.GetFileName(Path.GetDirectoryName(target)) ?? "";
        if (!next.Mods.Any(m => m.Id != mod.Id && Paths.CI.Equals(m.Source, prior.Source))) next.Imports.Remove(prior.Source);
        return next;
    }

    public List<Mod> RelatedVersions(Mod candidate)
    {
        // File overlap is a suggestion only. Prefer a shared archive stem to ubiquitous effect paths.
        static string Stem(string path) => System.Text.RegularExpressions.Regex.Replace(
            Path.GetFileNameWithoutExtension(path), @"(?:[_ .-]+v?\d+(?:[._-]\d+)*)+$", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var paths = candidate.Files.Select(f => f.Path).ToHashSet(Paths.CI);
        var stem = Stem(candidate.Source);
        return State.Mods.Select(m => new { Mod = m, Same = Paths.CI.Equals(Stem(m.Source),stem),
                Shared = m.Files.Count(f => paths.Contains(f.Path)) })
            .Where(x => x.Same || x.Shared > 0 && 2L * x.Shared >= Math.Max(paths.Count,x.Mod.Count))
            .OrderByDescending(x => x.Same).ThenByDescending(x => (double)x.Shared / Math.Max(paths.Count,x.Mod.Count))
            .ThenBy(x => x.Mod.Name,Paths.CI).Select(x => x.Mod).ToList();
    }

    public static void SelectVariant(LibraryState next, Mod chosen, bool ignoreRoot)
    {
        Inventory.Select(chosen, chosen.Files.Select(f => f.Path), true, ignoreRoot);
        DeactivateAlternatives(next,chosen);
    }

    public static void DeactivateAlternatives(LibraryState next,Mod chosen)
    {
        if (chosen.Active.Count == 0 || chosen.Family.Length == 0) return;
        foreach (var mod in next.Mods.Where(m => m.Id != chosen.Id && Paths.CI.Equals(m.Family, chosen.Family)))
            mod.Active.Clear();
    }

    public List<HealthFinding> Audit(CancellationToken token)
    {
        var issues = new List<HealthFinding>();
        var winners = Winners(State.Mods);
        foreach (var m in State.Mods)
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(m.Source) && !Directory.Exists(m.Source))
                issues.Add(new("Missing source", m.Source, m.Id, m.Name));
        }
        foreach (var (path, win) in winners)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var file = Paths.Target(State.Game,path);
                if (!File.Exists(file)) issues.Add(new("Missing deployed file",path,win.Mod.Id,win.Mod.Name));
                else if (Paths.Digest(file) != win.File.Hash) issues.Add(new("Changed deployed file",path,win.Mod.Id,win.Mod.Name));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { issues.Add(new("Could not inspect · " + ex.Message,path)); }
        }
        var root = Paths.Target(State.Game,"nativePC");
        var folders = new Stack<string>();
        if (Directory.Exists(root)) folders.Push(root);
        var opts = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        while (folders.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var child in Directory.EnumerateDirectories(folder,"*",opts)) folders.Push(child);
                foreach (var file in Directory.EnumerateFiles(folder,"*",opts))
                {
                    token.ThrowIfCancellationRequested();
                    var relative = Path.GetRelativePath(State.Game,file).Replace('\\','/');
                    if (!winners.ContainsKey(relative)) issues.Add(new("Unmanaged game file",relative));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { issues.Add(new("Could not inspect · " + ex.Message,folder)); }
        }
        return issues;
    }

    public void Relink(string id, string archive, CancellationToken token)
    {
        var next = Copy();
        var prior = next.Mods.Single(m => m.Id == id).Source;
        if (File.Exists(prior) || Directory.Exists(prior)) throw new IOException("The original source is available again.");
        var siblings = next.Mods.Where(m => Paths.CI.Equals(m.Source,prior)).ToArray();
        var created = new HashSet<string>();
        using var guard = File.OpenRead(archive);
        try
        {
            var choices = Inspect(archive,token,created);
            foreach (var mod in siblings)
            {
                var hashes = mod.Files.ToDictionary(f => f.Path,f => f.Hash,Paths.CI);
                var match = choices.Find(c => c.Count == hashes.Count && c.Files.All(f => hashes.GetValueOrDefault(f.Path) == f.Hash));
                if (match == null) throw new IOException("The selected archive does not contain the recorded paths and contents for " + mod.Name);
                mod.Source = archive;
                mod.Group = match.Group;
                Inventory.Metadata(mod);
            }
            token.ThrowIfCancellationRequested();
            next.Imports.Remove(prior);
            if (choices.Count == 1) next.Imports[archive] = Stamp(archive);
            Save(next);
        }
        finally { Compact(created); }
    }
}

