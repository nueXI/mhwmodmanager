using System.Text;
using System.Text.Json.Nodes;

namespace Mhw;

internal static class LoaderLogChecks
{
    public static void Run(string root)
    {
        var game=Directory.CreateDirectory(Path.Combine(root,"game")).FullName;
        var data=Path.Combine(root,"data");
        var plugins=Directory.CreateDirectory(Path.Combine(game,"nativePC","plugins","CSharp","Loader")).FullName;
        var source=Path.Combine(plugins,"SharpPluginLoader.log");
        var relative=Path.GetRelativePath(game,source);
        File.WriteAllText(Path.Combine(game,"config.txt"),"not a log");
        File.WriteAllText(source,"first\n");
        static LogCapture WaitFor(LoaderLogCapture tracker,string relative,int count,string contents)
        {
            LogCapture? found=null;
            bool ready=SpinWait.SpinUntil(()=>
            {
                var rows=tracker.Snapshot(-1).Files!.Where(c=>Paths.CI.Equals(c.Source,relative)).ToArray();
                if(rows.Length!=count) return false;
                found=rows.FirstOrDefault(r=>LoaderLogCapture.Tail(r.Path)==contents);
                return found!=null;
            },TimeSpan.FromSeconds(10));
            return ready ? found! : throw new Exception("Log history failed for "+relative+" · "+tracker.Snapshot(-1).Status);
        }
        string archive;
        using(var tracker=new LoaderLogCapture(game,data))
        {
            archive=WaitFor(tracker,relative,1,"first\n").Path;
            using(var writer=new FileStream(source,FileMode.Append,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete))
            {
                writer.Write(Encoding.UTF8.GetBytes("部分"));writer.Flush();
                WaitFor(tracker,relative,1,"first\n部分");
            }
            var log=Path.Combine(game,"loader.log");
            File.WriteAllText(log,"[DEBUG] test");
            WaitFor(tracker,"loader.log",1,"[DEBUG] test");
            File.WriteAllText(source,"next");
            WaitFor(tracker,relative,2,"next");
            if(File.ReadAllText(archive)!="first\n部分") throw new Exception("Prior log lost on truncate");
            File.Move(log,log+".1");
            File.WriteAllText(log,"second generation");
            WaitFor(tracker,"loader.log",2,"second generation");
            WaitFor(tracker,"loader.log.1",1,"[DEBUG] test");
            if(tracker.Snapshot(-1).Files!.Any(f=>f.Source=="config.txt")) throw new Exception("Non-log captured");
        }
        File.AppendAllText(source,"\nresume");
        using(var resumed=new LoaderLogCapture(game,data))
        {
            WaitFor(resumed,relative,2,"next\nresume");
            var large=Path.Combine(game,"wide.log");
            File.WriteAllText(large,new string('x',150000)+"終",Encoding.Unicode);
            if(!SpinWait.SpinUntil(()=>resumed.Snapshot(-1).Files!.Any(f=>f.Source=="wide.log" &&
                f.Bytes==new FileInfo(large).Length && LoaderLogCapture.Tail(f.Path).EndsWith("終",StringComparison.Ordinal)),
                TimeSpan.FromSeconds(8))) throw new Exception("Large UTF-16 log");
            var viewer=new LoaderLogsWindow(resumed,()=>{}) {ShowActivated=false,ShowInTaskbar=false,Opacity=0};
            viewer.Show(); viewer.UpdateLayout(); viewer.Close();
        }
        File.WriteAllText(Path.Combine(game,"loader.dll"),"fixture");
        var configPath=Path.Combine(game,"loader-config.json");
        File.WriteAllText(configPath,"{\"logfile\":false,\"logLevel\":\"ERROR\",\"logcmd\":true,\"SPL\":{\"MenuKey\":\"F9\"}}");
        var verbose=new StrackerSettings(true,"DEBUG",true);
        verbose.Apply(game);
        var json=JsonNode.Parse(File.ReadAllText(configPath))!;
        if(StrackerSettings.Read(game)!=verbose || !(bool)json["logcmd"]! || (string?)json["SPL"]!["MenuKey"]!="F9")
            throw new Exception("Stracker settings preservation");
    }
}
