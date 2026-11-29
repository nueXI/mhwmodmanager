using System.Collections.Concurrent;

namespace Mhw;

// Queue paths on the filesystem callback thread. All library access stays on the UI thread.
internal sealed class GameChanges : IDisposable
{
    readonly FileSystemWatcher watcher;
    readonly ConcurrentDictionary<string, byte> pending = new(Paths.CI);
    volatile HashSet<string> files = new(Paths.CI);
    volatile HashSet<string> folders = new(Paths.CI);
    int overflow;
    public string Game { get; }
    public GameChanges(LibraryState state)
    {
        Game = state.Game;
        Update(state);
        watcher = new(Game) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.DirectoryName };
        watcher.Changed += (_, e) => Queue(e.Name);
        watcher.Created += (_, e) => Queue(e.Name);
        watcher.Deleted += (_, e) => Queue(e.Name);
        watcher.Renamed += (_, e) => { Queue(e.OldName); Queue(e.Name); };
        watcher.Error += (_, _) => Interlocked.Exchange(ref overflow, 1);
        watcher.EnableRaisingEvents = true;
    }
    public void Update(LibraryState state)
    {
        var known = state.Mods.SelectMany(m => m.Files).Select(f => f.Path).ToHashSet(Paths.CI);
        var parents = new HashSet<string>(Paths.CI);
        foreach (var path in known)
            for (int i = path.IndexOf('/'); i >= 0; i = path.IndexOf('/', i + 1)) parents.Add(path[..i]);
        files = known; folders = parents;
    }
    void Queue(string? name)
    {
        if (name == null) return;
        var path = name.Replace('\\', '/');
        if (files.Contains(path)) pending.TryAdd(path, 0);
        else if (folders.Contains(path)) Interlocked.Exchange(ref overflow, 1);
    }
    public bool IsStale(LibraryState state)
    {
        if (Interlocked.Exchange(ref overflow, 0) != 0) return true;
        bool stale = false;
        foreach (var path in pending.Keys)
        {
            if (!pending.TryRemove(path, out _)) continue;
            var cached = state.Disk.GetValueOrDefault(path);
            var info = new FileInfo(Path.Combine(Game, path));
            if (cached == null || (info.Exists ? cached.Size != info.Length || cached.Modified != info.LastWriteTimeUtc.Ticks : cached.Hash != null))
                stale = true;
        }
        return stale;
    }
    public void Dispose() => watcher.Dispose();
}
