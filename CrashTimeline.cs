using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Mhw;

internal readonly record struct CaptureInterval(long From,long To,DateTime First,DateTime Last)
{
    public static void Save(string archive,long from,long to,DateTime first,DateTime last)
    {
        if(first>last || to<=from) return;
        File.AppendAllText(archive+".times",$"{from} {to} {first.Ticks} {last.Ticks}\n");
    }

    public static IEnumerable<CaptureInterval> Read(string archive)
    {
        if(!File.Exists(archive+".times")) yield break;
        using var file=new FileStream(archive+".times",FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var reader=new StreamReader(file);
        while(reader.ReadLine() is {} line)
        {
            var parts=line.Split(' ');
            if(parts.Length==4 && long.TryParse(parts[0],out long from) && long.TryParse(parts[1],out long to)
                && long.TryParse(parts[2],out long first) && long.TryParse(parts[3],out long last)
                && first>0 && last>=first && last<=DateTime.MaxValue.Ticks)
                yield return new(from,to,new(first,DateTimeKind.Utc),new(last,DateTimeKind.Utc));
        }
    }

    public DateTime? Resolve(TimeSpan clock)
    {
        if(Last-First>TimeSpan.FromHours(12)) return null;
        var firstBound=First.AddSeconds(-1);
        var lastBound=Last;
        DateTime? result=null;
        for(int day=-1;day<=1;day++)
        {
            var wall=DateTime.SpecifyKind(Last.Date.AddDays(day)+clock,DateTimeKind.Unspecified);
            if(!Accept(DateTime.SpecifyKind(wall,DateTimeKind.Utc))) return null;
            if(!TimeZoneInfo.Local.IsAmbiguousTime(wall) && !TimeZoneInfo.Local.IsInvalidTime(wall)
                && !Accept(wall.ToUniversalTime())) return null;
        }
        return result;
        bool Accept(DateTime candidate)
        {
            // Whole-second log timestamps can precede observation by a fractional second.
            if(candidate<firstBound || candidate>lastBound) return true;
            if(result.HasValue && result!=candidate) return false;
            result=candidate; return true;
        }
    }
}

internal sealed record CrashLine(DateTime Utc,string Text,bool Inferred,long Order);
internal sealed class CrashTimeline
{
    public const int Limit=8;
    readonly Dictionary<(GameCrash,string),List<CrashLine>> groups=new();
    internal readonly SortedSet<string> Sources=new(Paths.CI);
    internal readonly HashSet<string> Undated=new(Paths.CI);
    internal readonly HashSet<string> Warnings=new();
    internal IReadOnlyList<CrashLine> Lines(GameCrash crash,string source) =>
        groups.TryGetValue((crash,source),out var lines)?lines:Array.Empty<CrashLine>();

    static readonly Regex Stamp=new(@"^\s*\[?\s*(?:(?<date>\d{4}-\d\d-\d\d)[T ])?(?<clock>\d\d:\d\d:\d\d(?:[.,]\d{1,7})?)(?<zone>Z|[+-]\d\d:\d\d)?(?=[\s\]\|]|$)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    static DateTime? Parse(Match m,CaptureInterval? anchor,out bool inferred)
    {
        inferred=!m.Groups["date"].Success;
        string clock=m.Groups["clock"].Value.Replace(',','.');
        if(inferred) return TimeSpan.TryParse(clock,CultureInfo.InvariantCulture,out var t) && t>=TimeSpan.Zero && t<TimeSpan.FromDays(1) ? anchor?.Resolve(t) : null;
        string iso=m.Groups["date"].Value+"T"+clock;
        if(m.Groups["zone"].Success) return DateTimeOffset.TryParse(iso+m.Groups["zone"].Value,CultureInfo.InvariantCulture,DateTimeStyles.None,out var z)?z.UtcDateTime:null;
        return DateTime.TryParse(iso,CultureInfo.InvariantCulture,DateTimeStyles.None,out var time)
            && !TimeZoneInfo.Local.IsAmbiguousTime(time) && !TimeZoneInfo.Local.IsInvalidTime(time) ? time.ToUniversalTime():null;
    }

    public static DateTime LowerBound(GameCrash crash,DateTime? previous) =>
        crash.Start is {} start && start<=crash.Utc ? start :
        previous is {} prev && prev>crash.Utc.AddHours(-1) ? prev.AddTicks(1) : crash.Utc.AddHours(-1);

    public static CrashTimeline Build(IEnumerable<GameCrash> reports,IEnumerable<LogCapture> captures,CancellationToken token)
    {
        var result=new CrashTimeline();
        var rows=reports.OrderBy(c=>c.Utc).ToArray();
        if(rows.Length==0) return result;
        var ends=rows.Select(c=>c.Utc).ToArray();
        var starts=rows.Select((c,i)=>LowerBound(c,i==0?null:ends[i-1])).ToArray();
        var earliest=(DateTime[])starts.Clone();
        for(int i=earliest.Length-2;i>=0;i--) if(earliest[i+1]<earliest[i]) earliest[i]=earliest[i+1];
        long order=0;
        foreach(var file in captures.OrderBy(c=>c.Started))
        {
            token.ThrowIfCancellationRequested();
            bool anchored=false;
            result.Sources.Add(file.Source);
            try
            {
                using var intervals=CaptureInterval.Read(file.Path).GetEnumerator();
                bool more=intervals.MoveNext();
                foreach(var (offset,raw) in ReadLines(file,token))
                {
                    var m=Stamp.Match(raw);
                    if(!m.Success) continue;
                    while(more && intervals.Current.To<=offset) more=intervals.MoveNext();
                    var interval=more && intervals.Current.From<=offset ? intervals.Current : (CaptureInterval?)null;
                    if(Parse(m,interval,out bool inferred) is not DateTime time) continue;
                    anchored=true;
                    int i=Array.BinarySearch(ends,time);
                    if(i<0) i=~i;
                    else while(i>0 && ends[i-1]==time) i--;
                    for(;i<rows.Length && earliest[i]<=time;i++)
                    {
                        if(time<starts[i]) continue;
                        var key=(rows[i],file.Source);
                        if(!result.groups.TryGetValue(key,out var group)) result.groups[key]=group=new(Limit);
                        var line=new CrashLine(time,raw,inferred,++order);
                        int index=group.FindLastIndex(x=>x.Utc<=time)+1;
                        group.Insert(index,line);
                        if(group.Count>Limit) group.RemoveAt(0);
                    }
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {result.Warnings.Add(file.Source+" · "+ex.Message);}
            if(!anchored) result.Undated.Add(file.Source);
        }
        return result;
    }

    // Offsets are in the original bytes, including BOM and CRLF, matching the capture journal.
    static IEnumerable<(long Offset,string Text)> ReadLines(LogCapture capture,CancellationToken token)
    {
        using var file=new FileStream(capture.Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        long end=Math.Min(capture.Bytes,file.Length);
        byte[] probe=new byte[Math.Min(4,end)];
        file.ReadExactly(probe);
        Encoding encoding=Encoding.UTF8;
        int bom=0;
        foreach(var possible in new[]{Encoding.UTF32,new UTF32Encoding(true,true),Encoding.Unicode,Encoding.BigEndianUnicode,Encoding.UTF8})
        {
            byte[] prefix=possible.GetPreamble();
            if(probe.AsSpan().StartsWith(prefix)) {encoding=possible;bom=prefix.Length;break;}
        }
        int unit=encoding.GetByteCount("\n");
        byte[] eol=encoding.GetBytes("\n");
        long start=file.Position=bom;
        using var line=new MemoryStream();
        byte[] block=new byte[65536];
        bool clipped=false;
        while(file.Position<end)
        {
            token.ThrowIfCancellationRequested();
            long pos=file.Position;
            int count=(int)Math.Min(block.Length,end-pos);
            file.ReadExactly(block,0,count);
            for(int i=0;i<count;)
            {
                int j=i;
                if(unit==1) {j=Array.IndexOf(block,(byte)10,i,count-i);if(j<0) j=count;}
                else {while(j+unit<=count && !block.AsSpan(j,unit).SequenceEqual(eol)) j+=unit;if(j+unit>count) j=count;}
                int keep=(int)Math.Min(j-i,16384-line.Length);
                line.Write(block,i,keep);
                clipped|=keep<j-i;
                if(j==count) break;
                yield return (start,Decode());
                line.SetLength(0); clipped=false; i=j+unit; start=pos+i;
            }
        }
        if(line.Length>0) yield return (start,Decode());
        string Decode()=>encoding.GetString(line.GetBuffer(),0,(int)line.Length).TrimEnd('\r')+(clipped?"…":"");
    }
}

