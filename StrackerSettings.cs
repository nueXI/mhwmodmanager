using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mhw;

internal sealed record StrackerSettings(bool FileLogging,string Level,bool TracePaths)
{
    public static readonly string[] Levels=["ERROR","WARNING","INFO","DEBUG"];

    static (string Path,JsonObject Config,byte[] Bytes) ReadConfig(string game)
    {
        var path=Paths.Target(game,"loader-config.json");
        if (!File.Exists(Paths.Target(game,"loader.dll")) || !File.Exists(path))
            throw new IOException("Stracker’s loader.dll and loader-config.json were not both found in the game folder.");
        var bytes=File.ReadAllBytes(path);
        using var input=new MemoryStream(bytes);
        using var reader=new StreamReader(input,Encoding.UTF8,true);
        var json=JsonNode.Parse(reader.ReadToEnd()) as JsonObject ?? throw new InvalidDataException("Expected a JSON object in loader-config.json.");
        return (path,json,bytes);
    }

    public static StrackerSettings Read(string game)
    {
        var (_,config,_)=ReadConfig(game);
        return new(config["logfile"]?.GetValue<bool>() ?? false,
            config["logLevel"]?.GetValue<string>() ?? "ERROR",config["outputEveryPath"]?.GetValue<bool>() ?? false);
    }

    public void Apply(string game)
    {
        if (!Levels.Contains(Level)) throw new InvalidDataException("Choose a supported log level.");
        var (path,config,before)=ReadConfig(game);
        config["logfile"]=FileLogging;
        config["logLevel"]=Level;
        config["outputEveryPath"]=TracePaths;
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(temp,config.ToJsonString(new JsonSerializerOptions {WriteIndented=true})+Environment.NewLine);
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(before)) throw new IOException("Loader settings changed. Open settings again.");
            File.Replace(temp,path,null);
        }
        finally { File.Delete(temp); }
    }
}
