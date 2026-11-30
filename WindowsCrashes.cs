using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Xml.Linq;

namespace Mhw;

internal sealed record GameCrash(DateTime Utc, DateTime? Start, string Module, string Code, string Offset,
    string EventId, string WerId, string Report, long? Record)
{
    public string Label => $"{Utc.ToLocalTime():yyyy-MM-dd HH:mm:ss}   ·   {Module}";
}

internal static class WindowsCrashes
{
    const string Exe = "MonsterHunterWorld.exe";
    static bool Matches(string name,string path,string game) =>
        Paths.CI.Equals(name,Exe) && (path.Length==0 || Paths.CI.Equals(path,Path.Combine(game,Exe)));

    static DateTime? FileTime(string value,bool hex)
    {
        if(hex && value.StartsWith("0x",StringComparison.OrdinalIgnoreCase)) value=value[2..];
        if(!long.TryParse(value,hex?NumberStyles.HexNumber:NumberStyles.None,CultureInfo.InvariantCulture,out long n) || n<=0) return null;
        try { return DateTime.FromFileTimeUtc(n); } catch(ArgumentOutOfRangeException) { return null; }
    }

    static string Id(string value) => Guid.TryParse(value,out var id) && id!=Guid.Empty ? id.ToString("D") : "";
    internal static GameCrash? FromEvent(string xml,DateTime utc,long? record,string game)
    {
        var d=XDocument.Parse(xml).Descendants().Where(x=>x.Name.LocalName=="Data" && x.Attribute("Name")!=null)
            .ToDictionary(x=>(string)x.Attribute("Name")!,x=>x.Value,StringComparer.OrdinalIgnoreCase);
        string Get(string k)=>d.GetValueOrDefault(k,"");
        if(!Matches(Get("AppName"),Get("AppPath"),game)) return null;
        return new(utc,FileTime(Get("ProcessCreationTime"),true),Get("ModuleName"),Get("ExceptionCode"),
            Get("FaultingOffset"),Id(Get("IntegratorReportId")),"","",record);
    }

    internal static GameCrash? FromWer(IEnumerable<string> lines,string path,string game)
    {
        var values=new Dictionary<string,string>(Paths.CI);
        foreach(var line in lines)
        {
            int eq=line.IndexOf('=');
            if(eq>0) values[line[..eq]]=line[(eq+1)..];
        }
        string Get(string key)=>values.GetValueOrDefault(key,"");
        if(Get("EventType").ToUpperInvariant() is not ("APPCRASH" or "BEX" or "BEX64")) return null;
        var sig=new Dictionary<string,string>(Paths.CI);
        foreach(var key in values.Keys.Where(k=>k.StartsWith("Sig[") && k.EndsWith("].Name")))
            sig[values[key]]=Get(key[..^4]+"Value");
        string Field(string key)=>sig.GetValueOrDefault(key,"");
        if(!Matches(Get("Sig[0].Value"),Get("AppPath"),game) || FileTime(Get("EventTime"),false) is not DateTime time) return null;
        return new(time,null,Field("Fault Module Name"),Field("Exception Code"),Field("Exception Offset"),
            Id(Get("IntegratorReportIdentifier")),Id(Get("ReportIdentifier")),path,null);
    }

    internal static GameCrash[] Merge(IEnumerable<GameCrash> items)
    {
        var list=new List<GameCrash>();
        foreach(var item in items.OrderByDescending(c=>c.Record.HasValue))
        {
            int i=list.FindIndex(c=>item.EventId!="" && c.EventId==item.EventId || item.WerId!="" && c.WerId==item.WerId);
            if(i<0) { list.Add(item); continue; }
            var prior=list[i];
            if(item.Report!="" && prior.Report=="")
                list[i]=prior with {Utc=item.Utc,Report=item.Report,WerId=item.WerId,
                    Module=prior.Module.Length>0?prior.Module:item.Module,Code=prior.Code.Length>0?prior.Code:item.Code,
                    Offset=prior.Offset.Length>0?prior.Offset:item.Offset};
        }
        return list.OrderByDescending(c=>c.Utc).ToArray();
    }

    public static (GameCrash[] Items,string[] Warnings) Read(string game,CancellationToken token)
    {
        var entries=new List<GameCrash>();
        var warnings=new List<string>();
        try
        {
            var query=new EventLogQuery("Application",PathType.LogName,
                "*[System[Provider[@Name='Application Error'] and EventID=1000]]");
            using var reader=new EventLogReader(query);
            while(true)
            {
                token.ThrowIfCancellationRequested();
                using var row=reader.ReadEvent();
                if(row==null) break;
                if(row.TimeCreated is DateTime time && FromEvent(row.ToXml(),time.ToUniversalTime(),row.RecordId,game) is {} item) entries.Add(item);
            }
        }
        catch(Exception ex) when(ex is EventLogException or UnauthorizedAccessException or System.Security.SecurityException)
        {warnings.Add("Windows Application log: "+ex.Message);}
        foreach(var root in new[]{Environment.SpecialFolder.CommonApplicationData,Environment.SpecialFolder.LocalApplicationData})
        foreach(var folder in new[]{"ReportArchive","ReportQueue"})
        {
            string dir=Path.Combine(Environment.GetFolderPath(root),"Microsoft","Windows","WER",folder);
            try
            {
                foreach(var sub in Directory.EnumerateDirectories(dir,"*MonsterHunterWor*"))
                {
                    token.ThrowIfCancellationRequested();
                    string path=Path.Combine(sub,"Report.wer");
                    try { if(FromWer(File.ReadLines(path),path,game) is {} item) entries.Add(item); }
                    catch(IOException) { warnings.Add("A Windows report was unavailable."); }
                    catch(UnauthorizedAccessException) { warnings.Add("Access denied to a Windows report."); }
                }
            }
            catch(DirectoryNotFoundException) { }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {warnings.Add(dir+" · "+ex.Message);}
        }
        return (Merge(entries),warnings.Distinct().ToArray());
    }
}

