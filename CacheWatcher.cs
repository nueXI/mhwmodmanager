using System.Collections.Concurrent;

namespace Mhw;

internal sealed class CacheWatcher : IDisposable
{
    readonly FileSystemWatcher watcher;
    readonly ConcurrentDictionary<string, long> pending = new(Paths.CI);
    readonly HashSet<string> ready = new(Paths.CI);
    readonly EnumerationOptions options = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
    public string Folder => watcher.Path;
    public CacheWatcher(string folder)
    {
        Directory.CreateDirectory(folder);
        watcher = new(folder) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.DirectoryName };
        watcher.Created += (_, e) => Changed(e.FullPath);
        watcher.Changed += (_, e) => Changed(e.FullPath);
        watcher.Renamed += (_, e) => { Changed(e.OldFullPath); Changed(e.FullPath); };
        watcher.Deleted += (_, e) => Changed(e.FullPath);
        watcher.Error += (_, _) => _ = Task.Run(() => Discover(folder));
        watcher.EnableRaisingEvents = true;
        _ = Task.Run(() => Discover(folder));
    }
    void Discover(string folder)
    {
        try { foreach (var file in Directory.EnumerateFiles(folder, "*", options)) Queue(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
    }
    void Queue(string file)
    {
        if (Packages.Supported(file)) pending[file] = Environment.TickCount64;
    }
    void Changed(string file)
    {
        if (Packages.Supported(file)) Queue(file);
        else if (Directory.Exists(file)) _ = Task.Run(() => Discover(file));
    }
    public string[] Poll(HashSet<string> indexed)
    {
        foreach (var item in pending)
        {
            ready.Remove(item.Key);
            if (Environment.TickCount64 - item.Value < 1400) continue;
            if (!indexed.Contains(item.Key) && File.Exists(item.Key))
            {
                try { using var input = File.Open(item.Key, FileMode.Open, FileAccess.Read, FileShare.None); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                ready.Add(item.Key);
            }
            pending.TryRemove(item);
        }
        ready.RemoveWhere(indexed.Contains);
        return ready.Order(Paths.CI).ToArray();
    }
    public void Dismiss(IEnumerable<string> files) => ready.ExceptWith(files);
    public void Dispose() => watcher.Dispose();
}
