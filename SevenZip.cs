using System.Diagnostics;
using System.Text;

namespace Mhw;

// Windows libarchive cannot decode every RAR5 method. Stream individual files through
// a locally installed 7-Zip so the alternate reader never writes to the game or disk.
internal static class SevenZip
{
    public static string? Find()
    {
        var program = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return new[] { Path.Combine(program, "7-Zip", "7z.exe"), Path.Combine(program, "NVIDIA Corporation", "NVIDIA app", "7z.exe") }
            .FirstOrDefault(File.Exists);
    }
    static Process Start(string exe, params string[] args)
    {
        var info = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            UseShellExecute = false,
            StandardErrorEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        var p = Process.Start(info) ?? throw new IOException("Could not start 7-Zip.");
        p.StandardInput.Close();
        return p;
    }
    static void ReadOutput(Process p, Action<Stream> read)
    {
        var errors = p.StandardError.ReadToEndAsync();
        try { read(p.StandardOutput.BaseStream); }
        catch { if (!p.HasExited) p.Kill(); throw; }
        p.WaitForExit();
        var error = errors.GetAwaiter().GetResult();
        if (p.ExitCode != 0) throw new InvalidDataException("7-Zip could not read this package: " + error.Trim());
    }
    public static void Read(string exe, string path, Action<string, Action<Stream>> add)
    {
        using var listing = Start(exe, "l", "-slt", "-ba", "-sccUTF-8", "--", path);
        using var text = new MemoryStream();
        ReadOutput(listing, s => s.CopyTo(text));
        var records = Encoding.UTF8.GetString(text.ToArray()).Replace("\r", "").Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        var seen = new HashSet<string>(Paths.CI);
        foreach (var record in records)
        {
            var fields = record.Split('\n').Select(l => l.Split(" = ", 2)).Where(pair => pair.Length == 2).ToDictionary(pair => pair[0], pair => pair[1]);
            if (fields.GetValueOrDefault("Folder") == "+" || fields.GetValueOrDefault("Alternate Stream") == "+" ||
                new[] { "Symbolic Link", "Hard Link", "Copy Link" }.Any(k => !string.IsNullOrEmpty(fields.GetValueOrDefault(k)))) continue;
            var name = Paths.Clean(fields["Path"]);
            if (!seen.Add(name)) throw new InvalidDataException("Duplicate archive entry: " + name);
            add(name, o =>
            {
                using var extract = Start(exe, "x", "-so", "-spd", "-bd", "-sccUTF-8", "--", path, fields["Path"]);
                ReadOutput(extract, s => s.CopyTo(o));
            });
        }
    }
}
