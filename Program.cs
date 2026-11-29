using System.Windows;
using UEManager.Core.Stores;

[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
namespace Mhw;

internal static class Program
{
    static string DataFolder()
    {
        var folder = AppContext.BaseDirectory;
        var link = Path.Combine(folder, "library-location.txt");
        static string Linked(string link)
        {
            var path = File.ReadAllText(link).Trim();
            if (!Path.IsPathFullyQualified(path) || !File.Exists(Path.Combine(path, "library.json")))
                throw new IOException("The linked project library is unavailable: " + path);
            return path;
        }
        if (File.Exists(link)) return Linked(link);
        if (File.Exists(Path.Combine(folder, "Data", "library.json"))) return Path.Combine(folder, "Data");
        for (var dir = new DirectoryInfo(folder); dir != null; dir = dir.Parent)
        {
            if (!File.Exists(Path.Combine(dir.FullName, "MHWModManager.csproj"))) continue;
            var developmentLink = Path.Combine(dir.FullName,"App","library-location.txt");
            return File.Exists(developmentLink) ? Linked(developmentLink) : Path.Combine(dir.FullName,"App","Data");
        }
        return Path.Combine(folder, "Data");
    }
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            if (args is ["--self-test", var scratch]) { Checks.Run(scratch); return 0; }
            if (args is ["--refresh-index", var dataFolder, var database])
            {
                using var index = new Library(dataFolder);
                index.ImportLegacyInfo(database);
                return 0;
            }
            if (args is ["--migrate", var game, var cache, var data, var report])
            {
                using var library = new Library(data);
                library.SetGame(game);
                var result = library.Prepare(cache, _ => { });
                library.Adopt(result);
                library.Compact();
                File.WriteAllLines(report, result.Messages.Concat(result.Mods.Select(m => $"{m.Status}  {m.Active.Count}/{m.Count}  {m.Name}")));
                return 0;
            }
            var app = new Application();
            using var lib = new Library(DataFolder());
            if (lib.State.Game == "")
            {
                try
                {
                    var found = SteamLibrary.FindApp("582010");
                    if (found != null) lib.SetGame(found.InstallPath);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                {
                    System.Diagnostics.Trace.TraceWarning(ex.Message);
                }
            }
            return app.Run(new MainWindow(lib));
        }
        catch (Exception ex)
        {
            if (args.Length > 0) { Console.Error.WriteLine(ex); return 1; }
            MessageBox.Show(ex.Message, "MHW Mod Manager", MessageBoxButton.OK, MessageBoxImage.Error); return 1;
        }
    }
}
