using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Mhw;

internal sealed record LogCapture(string Source, string Path, DateTime Started, long Bytes)
{
    public string Label => $"{Source}   ·   {Started.ToLocalTime():g}";
}

internal sealed class LoaderLogCapture : IDisposable
{
    public string Game { get; }
    public string History { get; }
    readonly Dictionary<string,LogCapture> captures = new(Paths.CI);
    readonly Dictionary<string,LogCapture> latest = new(Paths.CI);
    readonly Dictionary<string,(string Id,long Size,long WriteTime)> observed = new(Paths.CI);
    readonly HashSet<string> sources = new(Paths.CI);
    readonly ConcurrentDictionary<string,byte> arrivals = new(Paths.CI);
    readonly CancellationTokenSource stop = new();
    readonly Task worker;
    readonly object sync = new();
    readonly Dictionary<string,DateTime> lastCompleteRead = new(Paths.CI);
    readonly DateTime monitorStarted = DateTime.UtcNow;
    int rescan = 1;
    int resetWatcher;
    long revision;
    string status = "Discovering log files…";
    FileSystemWatcher? watcher;
    DateTime retryWatcher;

    public LoaderLogCapture(string game, string data)
    {
        Game = Path.GetFullPath(game);
        History = Path.Combine(Path.GetFullPath(data),"LoaderLogs");
        worker = Task.Run(Monitor);
    }

    public (long Revision, string Status, LogCapture[]? Files) Snapshot(long seen)
    {
        lock (sync)
            return (revision,status,seen == revision ? null : captures.Values.OrderByDescending(c=>c.Started)
                .ThenBy(c=>c.Source,Paths.CI).ToArray());
    }

    public static bool IsLog(string path)
    {
        var name = Path.GetFileName(path);
        if (name.EndsWith(".log",StringComparison.OrdinalIgnoreCase)) return true;
        var rotated = name.LastIndexOf(".log.",StringComparison.OrdinalIgnoreCase);
        if (rotated >= 0)
        {
            var suffix = name[(rotated+5)..];
            return Paths.CI.Equals(suffix,"old") || Paths.CI.Equals(suffix,"bak") ||
                suffix.Length>0 && suffix.All(c=>char.IsAsciiDigit(c) || c is '-' or '_' or '.');
        }
        return name.EndsWith(".txt",StringComparison.OrdinalIgnoreCase) &&
            (Path.GetFileNameWithoutExtension(name).Contains("log",StringComparison.OrdinalIgnoreCase) ||
             path.Split('/','\\').SkipLast(1).Any(d=>Paths.CI.Equals(d,"logs") || Paths.CI.Equals(d,"log")));
    }

    void StartWatcher()
    {
        watcher?.Dispose();
        watcher = null;
        var next = new FileSystemWatcher(Game) { IncludeSubdirectories=true,
            NotifyFilter=NotifyFilters.FileName | NotifyFilters.DirectoryName, InternalBufferSize=32768 };
        void Arrival(string full)
        {
            if (IsLog(Path.GetRelativePath(Game,full)) || Directory.Exists(full)) arrivals[full]=0;
        }
        next.Created += (_,e)=>Arrival(e.FullPath);
        next.Renamed += (_,e)=>Arrival(e.FullPath);
        next.Error += (_,_)=>Interlocked.Exchange(ref resetWatcher,1);
        try { next.EnableRaisingEvents=true; watcher=next; }
        catch { next.Dispose(); throw; }
    }

    void Discover(string folder)
    {
        var options=new EnumerationOptions { RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(folder,"*",options))
        {
            stop.Token.ThrowIfCancellationRequested();
            var relative=Path.GetRelativePath(Game,file);
            if (IsLog(relative)) sources.Add(relative);
        }
    }

    void Remember(LogCapture capture)
    {
        latest[capture.Source]=capture;
        lock (sync) { captures[capture.Path]=capture; revision++; }
    }

    void LoadHistory()
    {
        Directory.CreateDirectory(History);
        var options=new EnumerationOptions {RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint};
        foreach (var path in Directory.EnumerateFiles(History,"*.log",options).Order(Paths.CI))
        {
            stop.Token.ThrowIfCancellationRequested();
            var parts=Path.GetFileNameWithoutExtension(path).Split('_');
            if (parts.Length!=3 || !DateTime.TryParseExact(parts[0],"yyyyMMdd-HHmmss-fffffff",
                System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.AssumeUniversal |
                System.Globalization.DateTimeStyles.AdjustToUniversal,out var time)) continue;
            var source=Path.GetRelativePath(History,Path.GetDirectoryName(path)!);
            Remember(new(source,path,time,new FileInfo(path).Length));
        }
    }

    async Task Monitor()
    {
        bool loaded=false;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var errors=new List<string>();
                bool backlog=false;
                try
                {
                    if (!loaded) { LoadHistory(); loaded=true; }
                    if (Interlocked.Exchange(ref resetWatcher,0)!=0)
                    {
                        watcher?.Dispose(); watcher=null; retryWatcher=DateTime.MinValue;
                    }
                    if (watcher==null && DateTime.UtcNow>=retryWatcher)
                    {
                        retryWatcher=DateTime.UtcNow.AddSeconds(30);
                        Interlocked.Exchange(ref rescan,1);
                        try { StartWatcher(); } catch(Exception ex) when (FileError(ex)) { errors.Add(ex.Message); }
                    }
                    if (Interlocked.Exchange(ref rescan,0)!=0) Discover(Game);
                    foreach (var full in arrivals.Keys)
                    {
                        if (!arrivals.TryRemove(full,out _)) continue;
                        var relative=Path.GetRelativePath(Game,full);
                        try
                        {
                            var safe=Paths.Target(Game,relative);
                            if (Directory.Exists(safe)) Discover(safe);
                            else if (IsLog(relative)) sources.Add(relative);
                        }
                        catch(Exception ex) when(FileError(ex)) { errors.Add(ex.Message); }
                    }
                    foreach (var source in sources.ToArray())
                    {
                        stop.Token.ThrowIfCancellationRequested();
                        try { backlog |= Capture(source); }
                        catch(FileNotFoundException) { sources.Remove(source); }
                        catch(DirectoryNotFoundException) { sources.Remove(source); }
                        catch(Exception ex) when(FileError(ex)) { errors.Add(source+" · "+ex.Message); }
                    }
                }
                catch(Exception ex) when(FileError(ex)) { errors.Add(ex.Message); Interlocked.Exchange(ref rescan,1); }
                lock(sync) status=errors.Count>0 ? "Capture warning · "+errors[0] :
                    watcher==null ? "Polling for log files · file discovery retries every 30 seconds" :
                    $"Watching {sources.Count} log files · listening for new files";
                if (!backlog) await Task.Delay(900,stop.Token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
        finally { watcher?.Dispose(); }
    }

    static bool FileError(Exception ex) => ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidDataException;
    const FileShare Reading=FileShare.ReadWrite|FileShare.Delete;

    static bool Matches(FileStream source, FileStream archived, long position, int count)
    {
        Span<byte> a=stackalloc byte[count], b=stackalloc byte[count];
        source.Position=archived.Position=position;
        source.ReadExactly(a); archived.ReadExactly(b);
        return a.SequenceEqual(b);
    }

    bool SameContents(FileStream source,FileStream saved)
    {
        source.Position=saved.Position=0;
        var a=new byte[65536];
        var b=new byte[a.Length];
        for(long remaining=saved.Length;remaining>0;)
        {
            stop.Token.ThrowIfCancellationRequested();
            var n=(int)Math.Min(a.Length,remaining);
            source.ReadExactly(a,0,n); saved.ReadExactly(b,0,n);
            if(!a.AsSpan(0,n).SequenceEqual(b.AsSpan(0,n))) return false;
            remaining-=n;
        }
        return true;
    }

    bool Capture(string relative)
    {
        var path=Paths.Target(Game,relative);
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,Reading);
        if (!GetFileInformationByHandle(input.SafeFileHandle,out var info)) throw new Win32Exception();
        var id=$"{info.Volume:X8}{info.IndexHigh:X8}{info.IndexLow:X8}";
        var length=input.Length;
        long written=((long)info.Written.dwHighDateTime<<32)|(uint)info.Written.dwLowDateTime;
        var observedAt=DateTime.UtcNow;
        var stamp=(id,length,written);
        latest.TryGetValue(relative,out var previous);
        long offset=0;
        var archive=previous?.Path;
        if (archive!=null && Path.GetFileName(archive).Contains("_"+id+"_",StringComparison.Ordinal) && File.Exists(archive))
        {
            if(previous!.Bytes==length && observed.TryGetValue(relative,out var prior) && prior==stamp)
            {lastCompleteRead[relative]=observedAt; return false;}
            using var saved=new FileStream(archive,FileMode.Open,FileAccess.Read,Reading);
            offset=saved.Length;
            int count=(int)Math.Min(128,offset);
            if (length<offset || !Matches(input,saved,0,count) || !Matches(input,saved,offset-count,count)) archive=null;
            else if (offset==length)
            {
                if(!SameContents(input,saved)) archive=null;
                else
                {
                    observed[relative]=stamp;
                    lastCompleteRead[relative]=observedAt;
                    if(previous.Bytes!=offset) Remember(previous with {Bytes=offset});
                    return false;
                }
            }
        }
        else archive=null;

        var started=previous?.Started ?? DateTime.UtcNow;
        var newCapture=archive==null;
        if (archive==null)
        {
            offset=0; started=DateTime.UtcNow;
            var folder=Paths.Target(History,relative);
            Directory.CreateDirectory(folder);
            archive=Path.Combine(folder,$"{started:yyyyMMdd-HHmmss-fffffff}_{id}_{Guid.NewGuid():N}.log");
        }
        using var output=new FileStream(archive,newCapture ? FileMode.CreateNew : FileMode.Open,FileAccess.Write,FileShare.Read|FileShare.Delete);
        if(newCapture) Remember(new(relative,archive,started,0));
        input.Position=output.Position=offset;
        // Limit one pass per source so a noisy plugin cannot starve the other logs.
        long remaining=Math.Min(length-offset,8L*1024*1024);
        byte[] buffer=System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            while(remaining>0)
            {
                stop.Token.ThrowIfCancellationRequested();
                int n=input.Read(buffer,0,(int)Math.Min(buffer.Length,remaining));
                if(n==0) break;
                output.Write(buffer,0,n); remaining-=n;
            }
            output.Flush();
            DateTime? since=lastCompleteRead.TryGetValue(relative,out var last) ? last : null;
            if(newCapture && since==null)
            {
                long created=((long)info.Created.dwHighDateTime<<32)|(uint)info.Created.dwLowDateTime;
                if(created>=monitorStarted.ToFileTimeUtc()) since=DateTime.FromFileTimeUtc(created);
            }
            if(since.HasValue && output.Length>offset)
            {
                try { CaptureInterval.Save(archive,offset,output.Length,since.Value,DateTime.UtcNow); }
                catch(Exception ex) when(FileError(ex)) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
            }
            Remember(new(relative,archive,started,output.Length));
            if(output.Length==length) {observed[relative]=stamp;lastCompleteRead[relative]=observedAt;}
            return output.Length<length && output.Length>offset;
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }

    public static string Tail(string path)
    {
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,Reading);
        using var reader=new StreamReader(stream,Encoding.UTF8,true);
        reader.Peek(); // Detect the byte order mark before seeking into a large file.
        var encoding=reader.CurrentEncoding;
        const int limit=128*1024;
        if (stream.Length<=limit) return reader.ReadToEnd();
        long start=stream.Length-limit;
        int align=encoding is UnicodeEncoding ? 2 : encoding is UTF32Encoding ? 4 : 1;
        reader.DiscardBufferedData(); stream.Position=start-start%align;
        return reader.ReadToEnd();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created,Accessed,Written;
        public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInformation information);

    public void Dispose()
    {
        stop.Cancel();
        try { worker.GetAwaiter().GetResult(); }
        finally { stop.Dispose(); }
    }
}
