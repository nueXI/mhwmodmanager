using System.Windows;
using System.Windows.Controls;

namespace Mhw;

public partial class MainWindow
{
    LoaderLogCapture? logCapture;
    LoaderLogsWindow? logViewer;
    CrashReportsWindow? crashViewer;

    void OpenCrashes(object sender,RoutedEventArgs args)
    {
        if(!GameReady()) return;
        SyncLogCapture();
        if(logCapture==null) return;
        if(crashViewer!=null)
        {
            if(crashViewer.WindowState==WindowState.Minimized) crashViewer.WindowState=WindowState.Normal;
            crashViewer.Activate();
            return;
        }
        var window=new CrashReportsWindow(logCapture){Owner=this};
        ThemeWindow(window);
        crashViewer=window;
        window.Closed+=(_,_)=>crashViewer=null;
        window.Show();
    }

    void SyncLogCapture()
    {
        if(logCapture!=null && Paths.CI.Equals(logCapture.Game,lib.State.Game)) return;
        CloseLogCapture();
        if(Directory.Exists(lib.State.Game)) logCapture=new LoaderLogCapture(lib.State.Game,lib.Root);
    }

    void CloseLogCapture()
    {
        crashViewer?.Close();
        logViewer?.Close();
        logCapture?.Dispose();
        logCapture=null;
    }

    void OpenLoaderLogs(object sender,RoutedEventArgs args)
    {
        if(!GameReady()) return;
        SyncLogCapture();
        if(logCapture==null) return;
        if(logViewer!=null)
        {
            if(logViewer.WindowState==WindowState.Minimized) logViewer.WindowState=WindowState.Normal;
            logViewer.Activate(); return;
        }
        var window=new LoaderLogsWindow(logCapture,ConfigureLoader) {Owner=this};
        ThemeWindow(window);
        logViewer=window;
        window.Closed+=(_,_)=>logViewer=null;
        window.Show();
    }

    void ConfigureLoader()
    {
        if (busy) { Notice("Wait for the current library operation to finish.","Stracker logging",logViewer); return; }
        try
        {
            var settings=StrackerSettings.Read(lib.State.Game);
            var panel=new StackPanel();
            var enabled=new CheckBox {Content="Write Stracker messages to loader.log",IsChecked=settings.FileLogging};
            panel.Children.Add(enabled);
            panel.Children.Add(new TextBlock {Text="Minimum message level",Margin=new Thickness(0,12,0,4)});
            var level=new ComboBox {ItemsSource=StrackerSettings.Levels,SelectedItem=settings.Level};
            panel.Children.Add(level);
            var paths=new CheckBox {Content="Trace every asset path",IsChecked=settings.TracePaths,Margin=new Thickness(0,12,0,0)};
            panel.Children.Add(paths);
            panel.Children.Add(new TextBlock {Text="DEBUG includes the most detail. Asset path tracing can generate large logs. Loader settings take effect the next time you start the game. Plugins may have their own logging settings.",
                TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,0)});
            if(!Dialog("Stracker logging",panel,"Save settings",owner:logViewer)) return;
            if(level.SelectedItem is not string chosen) throw new InvalidDataException("Choose a log level.");
            new StrackerSettings(enabled.IsChecked==true,chosen,paths.IsChecked==true).Apply(lib.State.Game);
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {Notice(ex.Message,"Stracker logging",logViewer);}
    }
}
