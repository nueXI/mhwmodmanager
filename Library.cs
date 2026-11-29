using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mhw;

internal class LibraryState
{
    public List<LibraryEvent> History { get; set; } = [];
    public DateTimeOffset? LastLaunch { get; set; }
    public List<PinnedLoadout> Pins { get; set; } = [];
    public LoadoutIdentity? CurrentLoadout { get; set; }
    public string? CacheFolder { get; set; }
    public DeploymentUndo? Undo { get; set; }
    public string Game { get; set; } = "";
    public string Revision { get; set; } = Guid.NewGuid().ToString("N");
    public List<Mod> Mods { get; set; } = [];
    public Dictionary<string, DiskFile> Disk { get; set; } = new(Paths.CI);
    public Dictionary<string, string?> Originals { get; set; } = new(Paths.CI);
    public Dictionary<string, string> Imports { get; set; } = new(Paths.CI);
}
internal record Change(string Path, string? Before, string? After);
internal record Transaction(string Game, string Revision, List<Change> Changes);
internal record Migration(List<Mod> Mods, List<string> Messages, Dictionary<string, string> Stamps, string? Cache = null);
internal record Impact(string Path, string Group);
internal sealed partial class Library : IDisposable
{
    public readonly string Root;
    public readonly Vault Vault;
    readonly FileStream gate;
    string Index => Path.Combine(Root, "library.json");
    string Journal => Path.Combine(Root, "pending.json");
    public LibraryState State { get; private set; }
    static readonly JsonSerializerOptions Json = new() { IgnoreReadOnlyProperties = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public Library(string root)
    {
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(Root);
        gate = new(Path.Combine(Root, "library.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Vault = new(Root);
        try
        {
            State = File.Exists(Index) ? Load<LibraryState>(Index) : new();
            Normalize(State);
            Recover();
        }
        catch { gate.Dispose(); throw; }
    }
    public void Dispose() => gate.Dispose();
    static T Load<T>(string file) => JsonSerializer.Deserialize<T>(File.ReadAllBytes(file), Json) ?? throw new InvalidDataException(file);
    static void Write<T>(string file, T value)
    {
        var tmp = file + ".new";
        using (var stream = File.Create(tmp))
        {
            JsonSerializer.Serialize(stream, value, Json);
            stream.Flush(true);
        }
        File.Move(tmp, file, true);
    }
    static void Normalize(LibraryState state)
    {
        state.Originals = new(state.Originals, Paths.CI);
        state.Imports = new(state.Imports, Paths.CI);
        state.Disk = new(state.Disk, Paths.CI);
    }
    public LibraryState Copy()
    {
        var next = JsonSerializer.Deserialize<LibraryState>(JsonSerializer.SerializeToUtf8Bytes(State, Json), Json)!;
        Normalize(next);
        return next;
    }
    public void Save(LibraryState state)
    {
        if (state.Undo != null)
        {
            var existing = State.Mods.ToDictionary(m => m.Id);
            var retained = state.Mods.Where(m => existing.ContainsKey(m.Id)).ToList();
            if (!retained.Select(m => m.Id).SequenceEqual(State.Mods.Select(m => m.Id)) ||
                retained.Any(m => !m.Active.SequenceEqual(existing[m.Id].Active, Paths.CI)) ||
                state.Mods.Any(m => !existing.ContainsKey(m.Id) && m.Active.Count > 0))
                state.Undo = null;
        }
        state.Revision = Guid.NewGuid().ToString("N");
        Write(Index, state);
        State = state;
    }
    public void SetGame(string game)
    {
        game = Path.TrimEndingDirectorySeparator(Path.GetFullPath(game));
        if (!File.Exists(Path.Combine(game, "MonsterHunterWorld.exe"))) throw new IOException("Choose the folder containing MonsterHunterWorld.exe.");
        if ((Root + "/").Replace('\\', '/').StartsWith(game.Replace('\\', '/') + "/", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Keep the manager library outside the game directory.");
        if (State.Mods.Count > 0 && !Paths.CI.Equals(game, State.Game))
            throw new IOException("This library belongs to " + State.Game + ". Use a separate portable copy for another game installation.");
        var next = Copy(); next.Game = game; Save(next);
    }
    public List<Mod> Inspect(string path, CancellationToken cancel = default, ISet<string>? created = null)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (Directory.Exists(full) && (Root.StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase) || Paths.CI.Equals(full, Root)
            || full.StartsWith(Root + "\\", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Choose a mod folder outside the manager's data directory.");
        return Packages.Read(full, Vault, cancel, created);
    }
    static Dictionary<string, (Mod Mod, Payload File)> Winners(IEnumerable<Mod> mods)
    {
        var winners = new Dictionary<string, (Mod, Payload)>(Paths.CI);
        foreach (var m in mods)
        {
            var active = m.Active.ToHashSet(Paths.CI);
            foreach (var f in m.Files.Where(f => active.Contains(f.Path))) winners[f.Path] = (m, f);
        }
        return winners;
    }
    void EnsureProviders()
    {
        if (detailRevision != State.Revision)
        {
            activeOwners = Winners(State.Mods);
            providers = State.Mods.SelectMany(mod => mod.Files.Select(file => (file.Path, Mod: mod)))
                .ToLookup(pair => pair.Path, pair => pair.Mod, Paths.CI);
            detailRevision = State.Revision;
        }
    }
    public Mod[] Overlaps(Mod mod, IEnumerable<Payload> files)
    {
        EnsureProviders();
        return files.SelectMany(f => providers![f.Path]).Where(m => m.Id != mod.Id)
            .DistinctBy(m => m.Id).OrderBy(m => m.Name, Paths.CI).ToArray();
    }
    public bool HasProvider(string path) { EnsureProviders(); return providers!.Contains(path); }
    public bool Shared(string path)
    {
        EnsureProviders();
        return providers![path].Skip(1).Any();
    }
    public string PriorityPreview(Mod mod, Payload file)
    {
        EnsureProviders();
        if (!mod.Active.Contains(file.Path, Paths.CI)) return "Enable this file to participate in priority.";
        var rank = State.Mods.IndexOf(mod);
        if (rank < 0 || rank + 1 == State.Mods.Count) return "Already at highest priority.";
        var next = State.Mods[rank + 1];
        var winner = activeOwners![file.Path].Mod;
        return winner.Id == next.Id ? "One priority higher → " + mod.Name : "One priority higher → " + winner.Name + " (same winner)";
    }
    public string Owner(string path)
    {
        EnsureProviders();
        return activeOwners!.TryGetValue(path, out var owner) ? owner.Mod.Name : "Unmanaged";
    }
    public void RefreshInventory(string? oldDatabase = null)
    {
        var next = Copy();
        var legacy = oldDatabase == null ? [] : Loadouts.Legacy(oldDatabase);
        foreach (var mod in next.Mods)
        {
            if (mod.ArchiveSize == null) Inventory.Metadata(mod);
            var old = legacy.Find(m => Paths.CI.Equals(m.Name, Path.GetFileName(mod.Source)));
            if (old != null) { mod.Created = old.Created; mod.Category = old.Category; }
            if ((mod.AddedAt == null || (old != null && mod.AddedFromCache)) && mod.Created.HasValue)
            {
                mod.AddedAt = new DateTimeOffset(mod.Created.Value);
                mod.AddedFromCache = true;
            }
        }
        Inventory.Scan(next, next.Mods.SelectMany(m => m.Files));
        Save(next);
    }
    public void ImportLegacyInfo(string database)
    {
        // Preserve the original records for local loadout review, including unmapped archives.
        var archive = Path.Combine(Root, "Legacy");
        Directory.CreateDirectory(archive);
        var snapshot = Path.Combine(archive, "mods.db");
        var temporary = snapshot + ".new";
        File.Copy(database, temporary, true);
        try
        {
            RefreshInventory(temporary);
            File.Move(temporary, snapshot, true);
        }
        finally { File.Delete(temporary); }
    }
    public Mod? FindDuplicate(Mod candidate)
    {
        var expected = candidate.Files.ToDictionary(f => f.Path, f => f.Hash, Paths.CI);
        return State.Mods.Find(m => m.Count == expected.Count && m.Files.All(f => expected.GetValueOrDefault(f.Path) == f.Hash));
    }
    string? detailRevision;
    Dictionary<string, (Mod Mod, Payload File)>? activeOwners;
    ILookup<string, Mod>? providers;
    public Migration Prepare(string cache, Action<string> progress, CancellationToken cancel = default)
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        var entries = Directory.EnumerateFiles(cache, "*", opts).Where(Packages.Supported).OrderBy(s => s, Paths.CI).ToArray();
        if (entries.Length == 0) throw new IOException("No supported archives in this folder.");
        var mods = new List<Mod>(); var notes = new List<string>(); var stamps = new Dictionary<string, string>(Paths.CI);
        for (int i = 0; i < entries.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var file = new FileInfo(entries[i]);
            var stamp = file.Length + "-" + file.LastWriteTimeUtc.Ticks;
            if (State.Imports.TryGetValue(file.FullName, out var old) && old == stamp) continue;
            if (State.Mods.Any(m => Paths.CI.Equals(m.Source, file.FullName)))
            { notes.Add(file.Name + " already exists. Use Replace to update it."); continue; }
            progress($"{i + 1}/{entries.Length}   {file.Name}");
            try { mods.AddRange(Inspect(file.FullName, cancel)); stamps[file.FullName] = stamp; }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
            { notes.Add(file.Name + " — " + ex.Message); }
        }
        foreach (var mod in mods)
        {
            if (mod.Created is DateTime date) { mod.AddedAt = new DateTimeOffset(date); mod.AddedFromCache = true; }
        }
        Match(mods, notes, progress, cancel);
        return new(mods, notes, stamps, Path.GetFullPath(cache));
    }
    public void Match(List<Mod> mods, List<string> notes, Action<string> progress, CancellationToken cancel = default)
    {
        var current = Winners(State.Mods);
        var byPath = mods.SelectMany(m => m.Files.Select(f => (Mod: m, File: f))).GroupBy(x => x.File.Path, Paths.CI);
        int visited = 0, ambiguous = 0, different = 0;
        foreach (var group in byPath)
        {
            cancel.ThrowIfCancellationRequested();
            if (++visited % 150 == 0) progress($"Comparing installed files · {visited:N0} paths");
            if (current.ContainsKey(group.Key)) continue;
            var dest = Paths.Target(State.Game, group.Key);
            var fi = new FileInfo(dest);
            if (!fi.Exists) continue;
            var candidates = group.Where(x => x.File.Size == fi.Length).ToList();
            if (candidates.Count == 0) { different++; continue; }
            var hash = Paths.Digest(dest);
            var matches = candidates.Where(x => x.File.Hash == hash).ToArray();
            if (matches.Length == 1) matches[0].Mod.Active.Add(group.Key);
            else if (matches.Length > 1) ambiguous++;
            else different++;
        }
        if (ambiguous > 0) notes.Add($"{ambiguous:N0} installed paths match multiple packages. Ownership was left unassigned.");
        if (different > 0) notes.Add($"{different:N0} existing paths differ from all corresponding candidates and were left unmanaged.");
    }
    public void Adopt(Migration result, string? relocatedFrom = null)
    {
        var next = Copy();
        next.CacheFolder ??= result.Cache ?? CacheFolder;
        if (relocatedFrom != null)
        {
            var target = result.Mods.Single().Source;
            foreach (var sibling in next.Mods.Where(m => Paths.CI.Equals(m.Source, relocatedFrom)))
                sibling.Source = target;
            next.Imports.Remove(relocatedFrom);
        }
        foreach (var m in result.Mods)
        {
            m.AddedAt ??= DateTimeOffset.UtcNow;
            foreach (var path in m.Active) next.Originals.TryAdd(path, null);
            next.Mods.Add(m);
        }
        foreach (var kv in result.Stamps) next.Imports[kv.Key] = kv.Value;
        Inventory.Scan(next, result.Mods.SelectMany(m => m.Files));
        if (result.Mods.Count != 0) RecordEvent(next,"Added to library",result.Mods.Select(m => m.Name));
        Save(next);
    }
    public int Compact(ISet<string>? candidates = null)
    {
        Recover();
        var retained = State.Mods.SelectMany(m => m.Files).Select(f => f.Hash).ToHashSet();
        foreach (var m in State.Mods)
            if (m.PreviewHash != null) retained.Add(m.PreviewHash);
        foreach (var original in State.Originals.Values)
            if (original != null) retained.Add(original);
        if (State.Undo is { } undo)
        {
            foreach (var file in undo.Files)
                if (file.Before != null) retained.Add(file.Before);
            foreach (var hash in undo.Originals.Values)
                if (hash != null) retained.Add(hash);
        }
        var dir = Path.Combine(Root, "objects");
        if (!Directory.Exists(dir)) return 0;
        int removed = 0;
        var opts = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var files = candidates == null ? Directory.EnumerateFiles(dir, "*", opts) : candidates.Select(Vault.Blob);
        foreach (var file in files)
        {
            var hash = Path.GetFileName(file);
            if (hash.Length == 64 && hash.All(char.IsAsciiHexDigit) && Paths.CI.Equals(file, Vault.Blob(hash)) && !retained.Contains(hash))
            { File.Delete(file); removed++; }
        }
        return removed;
    }
    public List<Impact> Preview(LibraryState next)
    {
        var before = Winners(State.Mods); var after = Winners(next.Mods);
        var changes = new List<Impact>();
        foreach (var path in before.Keys.Union(after.Keys, Paths.CI))
        {
            var had = before.TryGetValue(path, out var old);
            var has = after.TryGetValue(path, out var now);
            if (had && has && old.File.Hash == now.File.Hash)
            {
                if (old.Mod.Id != now.Mod.Id) changes.Add(new(path, "Ownership only → " + now.Mod.Name));
                continue;
            }
            string group;
            if (had && has) group = "Replaced by " + now.Mod.Name;
            else if (has) group = File.Exists(Paths.Target(State.Game, path)) ? "Back up and install · " + now.Mod.Name : "Install · " + now.Mod.Name;
            else group = State.Originals.GetValueOrDefault(path) != null ? "Restore original" : "Remove";
            changes.Add(new(path, group));
        }
        return changes;
    }
    public List<Payload> MatchingUnowned(Mod mod, IEnumerable<string> paths)
    {
        var selected = paths.ToHashSet(Paths.CI);
        EnsureProviders();
        return mod.Files.Where(f => selected.Contains(f.Path) && !activeOwners!.ContainsKey(f.Path)).Where(f =>
        {
            var dest = Paths.Target(State.Game, f.Path);
            return File.Exists(dest) && Paths.Digest(dest) == f.Hash;
        }).ToList();
    }
    public string RecycleStamp(Mod mod)
    {
        if (!Path.IsPathFullyQualified(mod.Source) || !Packages.Supported(mod.Source) || Directory.Exists(mod.Source))
            throw new IOException("This entry came from a folder. Use Remove from library to keep its source folder.");
        if (State.Mods.Any(m => m.Id != mod.Id && Paths.CI.Equals(m.Source, mod.Source)))
            throw new IOException("Another library entry uses this archive. Remove the other variant or choose Remove from library.");
        var archive = new FileInfo(mod.Source);
        if (!archive.Exists) throw new IOException("The source archive is missing. Use Remove from library to uninstall the entry.");
        var stamp = archive.Length + "-" + archive.LastWriteTimeUtc.Ticks;
        if ((State.Imports.TryGetValue(mod.Source, out var previous) && previous != stamp) ||
            (mod.ArchiveSize is long originalSize && originalSize != archive.Length))
            throw new IOException("The source archive has changed since import. Review it before removing it from disk.");
        return stamp;
    }
    public void RecycleDisabledMod(string id, string reviewedStamp)
    {
        var mod = State.Mods.Single(m => m.Id == id);
        if (mod.Active.Count != 0 || RecycleStamp(mod) != reviewedStamp)
            throw new IOException("The mod or its archive changed during uninstall. Review the entry again.");
        var next = Copy();
        next.Mods.RemoveAll(m => m.Id == id);
        next.Imports.Remove(mod.Source);
        RecordEvent(next,"Recycled archive · " + mod.Name,[mod.Source]);
        ArchiveRecycleBin.Send(mod.Source);
        Save(next);
    }
    public void Apply(LibraryState next, IReadOnlyList<Payload>? removeMatching = null, string? undoLabel = null, string? activityLabel = null)
    {
        Recover();
        if (!File.Exists(Path.Combine(State.Game, "MonsterHunterWorld.exe")))
            throw new IOException("The configured game installation is unavailable.");
        var before = Winners(State.Mods); var after = Winners(next.Mods);
        var edits = new List<Change>();
        var run = Guid.NewGuid().ToString("N");
        foreach (var file in removeMatching ?? [])
        {
            if (before.ContainsKey(file.Path) || after.ContainsKey(file.Path))
                throw new IOException("Another package owns " + file.Path);
            var dest = Paths.Target(State.Game, file.Path);
            if (!File.Exists(dest) || Paths.Digest(dest) != file.Hash)
                throw new IOException("The selected file changed: " + file.Path);
            if (Paths.Digest(Vault.Blob(file.Hash)) != file.Hash)
                throw new IOException("Cannot verify the recovery copy of " + file.Path);
            edits.Add(new(file.Path, file.Hash, null));
            next.Disk[file.Path] = new(-1, 0, null);
        }
        foreach (var path in before.Keys.Union(after.Keys, Paths.CI))
        {
            var had = before.TryGetValue(path, out var old); var has = after.TryGetValue(path, out var now);
            if (had && has && old.File.Hash == now.File.Hash) continue;
            var dest = Paths.Target(State.Game, path);
            string? actual = null;
            if (File.Exists(dest))
                actual = Vault.Store(path, o => { using var input = File.OpenRead(dest); input.CopyTo(o); }).Hash;
            if (!had) next.Originals[path] = actual;
            if (had && actual != null && actual != old.File.Hash)
            {
                var copy = Paths.Target(Path.Combine(Root, "Recovered", run), path);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(Vault.Blob(actual), copy);
            }
            var desired = has ? now.File.Hash : next.Originals.GetValueOrDefault(path);
            if (!has) next.Originals.Remove(path);
            if (actual != desired) edits.Add(new(path, actual, desired));
        }
        next.Revision = run;
        var priorMods = State.Mods.ToDictionary(m => m.Id);
        var appliedAt = DateTimeOffset.UtcNow;
        foreach (var mod in next.Mods)
        {
            if (!priorMods.TryGetValue(mod.Id, out var prior)) continue;
            mod.AddedAt = prior.AddedAt;
            mod.AddedFromCache = prior.AddedFromCache;
            mod.LastInstalledAt = prior.LastInstalledAt;
            if (mod.Active.Count == 0) continue;
            var previous = prior.Active.ToHashSet(Paths.CI);
            var selected = mod.Active.ToHashSet(Paths.CI);
            var previousFiles = prior.Files.Where(f => previous.Contains(f.Path)).ToDictionary(f => f.Path, f => f.Hash, Paths.CI);
            if (mod.Files.Any(f => selected.Contains(f.Path) && previousFiles.GetValueOrDefault(f.Path) != f.Hash))
                mod.LastInstalledAt = appliedAt;
        }
        if (edits.Count > 0) RequireGameClosed();
        next.Undo = undoLabel == null ? null : new(undoLabel,
            State.Mods.Select(m => new PriorSelection(m.Id, m.Active, m.LastInstalledAt)).ToList(),
            State.Originals, edits, State.CurrentLoadout);
        var log = new List<string>();
        foreach (var prior in State.Mods)
        {
            if (!next.Mods.Any(m=>m.Id==prior.Id)) log.Add("Removed entry · " + prior.Name);
        }
        foreach (var mod in next.Mods)
        {
            if (priorMods.TryGetValue(mod.Id,out var prior) && !Paths.CI.Equals(prior.Source,mod.Source))
                log.Add(Path.GetFileName(prior.Source) + " → " + Path.GetFileName(mod.Source));
        }
        foreach (var path in before.Keys.Union(after.Keys,Paths.CI))
        {
            var had = before.TryGetValue(path,out var old);
            var has = after.TryGetValue(path,out var current);
            if (had && has && old.Mod.Id == current.Mod.Id && old.File.Hash == current.File.Hash) continue;
            log.Add(path + " · " + (had ? old.Mod.Name : "Unmanaged") + " → " + (has ? current.Mod.Name : "Unmanaged"));
        }
        if (removeMatching != null) log.AddRange(removeMatching.Select(f => "Removed matching file · " + f.Path));
        foreach (var m in next.Mods)
            if (priorMods.TryGetValue(m.Id,out var prior) && !m.Active.SequenceEqual(prior.Active,Paths.CI))
                log.Add(m.Name + $" · {prior.Active.Count} → {m.Active.Count} selected");
        if (activityLabel != null || undoLabel != null || log.Count > 0)
            RecordEvent(next,activityLabel ?? undoLabel ?? "Deployment",log);
        var txn = new Transaction(State.Game, run, edits);
        Write(Journal, txn);
        try
        {
            foreach (var change in edits) Put(txn.Game, change.Path, change.Before, change.After);
            foreach (var path in before.Keys.Union(after.Keys, Paths.CI))
            {
                var had = before.TryGetValue(path, out var old);
                var has = after.TryGetValue(path, out var current);
                if (had && has && old.File.Hash == current.File.Hash) continue;
                var hash = has ? current.File.Hash : State.Originals.GetValueOrDefault(path);
                next.Disk[path] = DiskFile.Read(Paths.Target(next.Game, path), null, hash);
            }
            Inventory.Scan(next, next.Mods.SelectMany(m => m.Files).Where(f => !next.Disk.ContainsKey(f.Path)));
            Write(Index, next); State = next;
        }
        catch { Recover(); throw; }
        File.Delete(Journal);
    }
    void RequireGameClosed()
    {
        var executable = Path.Combine(State.Game, "MonsterHunterWorld.exe");
        foreach (var process in Process.GetProcessesByName("MonsterHunterWorld"))
        {
            using (process)
            {
                try
                {
                    var running = process.MainModule?.FileName;
                    if (running != null && !Paths.CI.Equals(running, executable) &&
                        !Paths.CI.Equals(Paths.FinalPath(running), Paths.FinalPath(executable))) continue;
                }
                catch (InvalidOperationException) when (process.HasExited) { continue; }
                catch (System.ComponentModel.Win32Exception) { }
                throw new IOException("Close Monster Hunter World before applying changes.");
            }
        }
    }
    void Recover()
    {
        if (!File.Exists(Journal)) return;
        var txn = Load<Transaction>(Journal);
        if (!Paths.CI.Equals(txn.Game, State.Game)) throw new IOException("Journal belongs to a different game folder.");
        if (txn.Revision != State.Revision)
            foreach (var change in txn.Changes.AsEnumerable().Reverse()) Put(txn.Game, change.Path, change.After, change.Before);
        File.Delete(Journal);
    }
    void Put(string game, string path, string? expected, string? desired)
    {
        var dest = Paths.Target(game, path);
        var actual = File.Exists(dest) ? Paths.Digest(dest) : null;
        if (actual == desired) return;
        if (actual != expected) throw new IOException("File changed during operation: " + path + ". Preserve the changed file before retrying.");
        if (desired == null) { File.Delete(dest); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        var tmp = dest + ".mhwm-" + Guid.NewGuid().ToString("N");
        try
        {
            File.Copy(Vault.Blob(desired), tmp);
            if (Paths.Digest(tmp) != desired) throw new IOException("Library copy failed verification for " + path);
            File.Move(tmp, dest, true);
        }
        finally { File.Delete(tmp); }
    }
}
