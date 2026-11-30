using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Mhw;

internal sealed class LoaderLogsWindow : Window
{
    readonly LoaderLogCapture capture;
    readonly ListBox files=new() { DisplayMemberPath=nameof(LogCapture.Label), MinWidth=180 };
    readonly TextBox preview=new() { IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.NoWrap,
        FontFamily=new FontFamily("Consolas"),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility=ScrollBarVisibility.Auto };
    readonly TextBlock status=new() {TextWrapping=TextWrapping.Wrap};
    readonly TextBlock loader=new() {TextWrapping=TextWrapping.Wrap};
    readonly TextBlock summary=new() { TextWrapping=TextWrapping.Wrap };
    readonly CheckBox follow=new() { Content="Follow latest",IsChecked=true,Margin=new Thickness(8,0,0,0),VerticalAlignment=VerticalAlignment.Center };
    readonly TextBox search=new() {MinWidth=115,Margin=new Thickness(8,0,0,0),ToolTip="Filter lines in the preview"};
    readonly Button open=new() {Content="Open full log"};
    readonly DispatcherTimer timer=new() {Interval=TimeSpan.FromSeconds(1)};
    long seen=-1;
    string? displayed;
    long displayedSize=-1;
    string raw="";
    bool updating;

    public LoaderLogsWindow(LoaderLogCapture capture,Action configure)
    {
        this.capture=capture;
        Title="Stracker & plugin logs"; Width=960; Height=590; MinWidth=620; MinHeight=380;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var body=new DockPanel {Margin=new Thickness(16)};
        Content=body;
        var head=new DockPanel {Margin=new Thickness(0,0,0,10)};
        var settings=new Button {Content="Loader logging…"};
        settings.Click+=(_,_)=>{configure(); ReadSettings();};
        DockPanel.SetDock(settings,Dock.Right); head.Children.Add(settings); head.Children.Add(loader);
        DockPanel.SetDock(head,Dock.Top); body.Children.Add(head);
        status.Margin=new Thickness(0,8,0,0);
        status.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        DockPanel.SetDock(status,Dock.Bottom);body.Children.Add(status);
        var grid=new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(0.8,GridUnitType.Star),MinWidth=180});
        grid.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(9)});
        grid.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(1.8,GridUnitType.Star),MinWidth=230});
        body.Children.Add(grid);
        grid.Children.Add(files);
        var splitter=new GridSplitter {HorizontalAlignment=HorizontalAlignment.Stretch,ResizeBehavior=GridResizeBehavior.PreviousAndNext,
            ResizeDirection=GridResizeDirection.Columns,Background=Brushes.Transparent};
        Grid.SetColumn(splitter,1);grid.Children.Add(splitter);
        var right=new DockPanel();Grid.SetColumn(right,2);grid.Children.Add(right);
        var toolbar=new WrapPanel { Margin=new Thickness(0,0,0,6) };
        open.Click+=(_,_)=>OpenFull();toolbar.Children.Add(open);
        toolbar.Children.Add(follow);
        toolbar.Children.Add(new TextBlock{Text="Find",Margin=new Thickness(12,0,0,0),VerticalAlignment=VerticalAlignment.Center});
        toolbar.Children.Add(search);DockPanel.SetDock(toolbar,Dock.Top);right.Children.Add(toolbar);
        summary.Margin=new Thickness(0,0,0,4);summary.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        DockPanel.SetDock(summary,Dock.Top);right.Children.Add(summary);right.Children.Add(preview);
        files.SelectionChanged+=(_,_)=>{if(!updating) ReadSelected();};
        search.TextChanged+=(_,_)=>Display();
        follow.Checked+=(_,_)=>preview.ScrollToEnd();
        timer.Tick+=(_,_)=>RefreshList();
        Loaded+=(_,_)=>{ReadSettings();RefreshList();timer.Start();};
        Closed+=(_,_)=>timer.Stop();
    }

    void ReadSettings()
    {
        try
        {
            var current=StrackerSettings.Read(capture.Game);
            loader.Text=$"Stracker’s Loader detected · file logging {(current.FileLogging?"on":"off")} · {current.Level}" +
                (current.TracePaths?" · asset path tracing on":"");
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or InvalidDataException)
        {loader.Text=ex.Message;}
    }

    void RefreshList()
    {
        var state=capture.Snapshot(seen); seen=state.Revision;
        status.Text=state.Status+"\nHistory: "+capture.History;
        if(state.Files==null) return;
        var previous=files.SelectedItem as LogCapture;
        var oldList=files.ItemsSource as LogCapture[];
        bool atLatest=previous!=null && oldList?.FirstOrDefault(f=>Paths.CI.Equals(f.Source,previous.Source))?.Path==previous.Path;
        updating=true;
        files.ItemsSource=state.Files;
        files.SelectedItem=previous==null ? state.Files.FirstOrDefault() :
            atLatest && follow.IsChecked==true ? state.Files.FirstOrDefault(f=>Paths.CI.Equals(f.Source,previous.Source)) :
            state.Files.FirstOrDefault(f=>f.Path==previous.Path);
        updating=false;
        ReadSelected();
    }

    void ReadSelected()
    {
        var entry=files.SelectedItem as LogCapture;
        open.IsEnabled=entry!=null;
        if(entry==null) { displayed=null;raw="";preview.Clear();summary.Text="Waiting for a log file…";return; }
        if(displayed==entry.Path && displayedSize==entry.Bytes) return;
        try
        {
            raw=LoaderLogCapture.Tail(entry.Path);
            displayed=entry.Path;displayedSize=entry.Bytes;
            summary.Text=$"{entry.Source} · {entry.Bytes:N0} bytes"+(entry.Bytes>128*1024?" · showing the latest 128 KiB":"");
            Display();
        }
        catch(IOException ex){summary.Text=ex.Message;}
        catch(UnauthorizedAccessException ex){summary.Text=ex.Message;}
    }

    void Display()
    {
        var offset=preview.VerticalOffset;
        preview.Text=string.IsNullOrEmpty(search.Text) ? raw :
            string.Join("\n",raw.Split('\n').Where(line=>line.Contains(search.Text,StringComparison.OrdinalIgnoreCase)));
        if(follow.IsChecked==true) preview.ScrollToEnd(); else preview.ScrollToVerticalOffset(offset);
    }

    void OpenFull()
    {
        if(files.SelectedItem is not LogCapture entry) return;
        try
        {
            var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"notepad.exe")) {UseShellExecute=false};
            start.ArgumentList.Add(entry.Path);Process.Start(start)?.Dispose();
        }
        catch(Exception ex) when(ex is IOException or System.ComponentModel.Win32Exception) {summary.Text=ex.Message;}
    }
}
