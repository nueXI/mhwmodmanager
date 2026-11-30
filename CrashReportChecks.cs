using System.Text;

namespace Mhw;

internal static class CrashReportChecks
{
    public static void Run(string scratch)
    {
        Directory.CreateDirectory(scratch);
        string game=Path.Combine(scratch,"game");
        DateTime utc=new(2026,11,30,4,27,26,DateTimeKind.Utc);
        string id=Guid.NewGuid().ToString();
        var wer=new[]{"EventType=BEX64","EventTime="+utc.ToFileTimeUtc(),"IntegratorReportIdentifier="+id,
            "Sig[0].Value=MonsterHunterWorld.exe","AppPath="+Path.Combine(game,"MonsterHunterWorld.exe"),
            "Sig[7].Name=Exception Code","Sig[7].Value=c0000005","Sig[6].Name=Exception Offset","Sig[6].Value=47890a"};
        var w=WindowsCrashes.FromWer(wer,"Report.wer",game)!;
        Check(w.Utc==utc && w.Code=="c0000005" && w.Offset=="47890a","WER signatures and UTC");
        Check(WindowsCrashes.FromWer(wer,"Report.wer",game+"other")==null,"different game installation");
        var start=utc.AddMinutes(-20);
        var e=WindowsCrashes.FromEvent($"<Event><EventData><Data Name='AppName'>MonsterHunterWorld.exe</Data><Data Name='IntegratorReportId'>{id}</Data><Data Name='ProcessCreationTime'>0x{start.ToFileTimeUtc():x}</Data><Data Name='ModuleName'>game.dll</Data></EventData></Event>",utc.AddSeconds(2),10,game)!;
        var c=WindowsCrashes.Merge([w,e,w]).Single();
        Check(c.Utc==utc && c.Start==start && c.Report==w.Report && c.Record==10 && c.Code==w.Code,"merge");
        var other=c with {Utc=utc.AddHours(-2),Start=null,EventId="",WerId="",Record=2};
        var p=Path.Combine(scratch,"dated.log");
        var rows=Enumerable.Range(1,12).Select(i=>$"[{utc.AddSeconds(-13+i):O}] sample {i}");
        File.WriteAllLines(p,new[]{$"[{other.Utc.AddMinutes(-10):O}] earlier session",$"[{start.AddMinutes(-1):O}] before start"}.Concat(rows)
            .Append($"[{utc.AddMilliseconds(1):O}] after crash"),Encoding.Unicode);
        var clk=Path.Combine(scratch,"clock.log");
        string clock=$"[ {utc.AddSeconds(-4):HH:mm:ss.fffffff} | SPL ] msg";
        File.WriteAllText(clk,clock+"\r\n"+clock+"\r\n");
        long from=Encoding.UTF8.GetByteCount(clock+"\r\n");
        CaptureInterval.Save(clk,from,from*2,utc.AddSeconds(-5),utc.AddSeconds(-3));
        var bare=Path.Combine(scratch,"untimed.log");
        File.WriteAllText(bare,"undated plugin output\n");
        LogCapture F(string path)=>new(Path.GetFileName(path),path,utc.AddDays(2),new FileInfo(path).Length);
        var timeline=CrashTimeline.Build([c,other],[F(p),F(clk),F(bare)],default);
        var matches=timeline.Lines(c,"dated.log");
        Check(matches.Count==8 && matches[0].Text.EndsWith("sample 5") && matches[^1].Text.EndsWith("sample 12"),"last eight before crash");
        Check(timeline.Lines(other,"dated.log").Single().Text.EndsWith("earlier session"),"old crash and imported dated logs");
        Check(timeline.Lines(c,"clock.log").Single() is {Inferred:true} l && l.Utc==utc.AddSeconds(-4),"clock with observed bytes only");
        Check(timeline.Undated.Contains("untimed.log"),"undated log");
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        try {CrashTimeline.Build([c],[F(p)],cancel.Token);throw new Exception("Cancellation ignored");} catch(OperationCanceledException) { }
    }
    static void Check(bool ok,string label) { if(!ok) throw new InvalidOperationException("Crash report check failed · "+label); }
}

