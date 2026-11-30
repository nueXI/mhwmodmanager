using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Mhw;

internal sealed class CrashReportsWindow : Window
{
    readonly LoaderLogCapture capture;
    readonly ListBox list=new(){DisplayMemberPath=nameof(GameCrash.Label)};
    readonly TextBox detail=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(10)};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    readonly Button refresh=new(){Content="Refresh"};
    readonly CancellationTokenSource stop=new();
    GameCrash[] reports=[];
    CrashTimeline? logs;

    public CrashReportsWindow(LoaderLogCapture capture)
    {
        this.capture=capture;
        Title="Monster Hunter World · Crash reports";
        Width=1050; Height=670; MinWidth=650; MinHeight=390;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var body=new DockPanel{Margin=new Thickness(16)};
        Content=body;
        var header=new DockPanel{Margin=new Thickness(0,0,0,12)};
        DockPanel.SetDock(header,Dock.Top);body.Children.Add(header);
        DockPanel.SetDock(refresh,Dock.Right);header.Children.Add(refresh);header.Children.Add(status);
        var grid=new Grid();
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star),MinWidth=180});
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(10)});
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(2,GridUnitType.Star),MinWidth=260});
        body.Children.Add(grid);grid.Children.Add(list);
        var grip=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,Background=Brushes.Transparent,
            ResizeDirection=GridResizeDirection.Columns,ResizeBehavior=GridResizeBehavior.PreviousAndNext};
        Grid.SetColumn(grip,1);grid.Children.Add(grip);
        Grid.SetColumn(detail,2);grid.Children.Add(detail);
        refresh.Click+=async(_,_)=>await Refresh();
        list.SelectionChanged+=(_,_)=>ShowSelected();
        Loaded+=async(_,_)=>await Refresh();
        Closed+=(_,_)=>stop.Cancel();
    }

    async Task Refresh()
    {
        refresh.IsEnabled=false;
        var token=stop.Token;
        try
        {
            status.Text="Reading Windows Application errors and archived reports…";
            var data=await Task.Run(()=>WindowsCrashes.Read(capture.Game,token),token);
            token.ThrowIfCancellationRequested();
            var selected=list.SelectedItem as GameCrash;
            reports=data.Items;logs=null;
            list.ItemsSource=reports;
            list.SelectedItem=reports.FirstOrDefault(r=>r==selected)??reports.FirstOrDefault();
            if(reports.Length==0) detail.Text="No Monster Hunter World crashes found in the available Windows records.";
            else ShowSelected();
            status.Text=$"{reports.Length} crash reports · Reading captured logs…";
            var files=capture.Snapshot(-1).Files??[];
            logs=await Task.Run(()=>CrashTimeline.Build(reports,files,token),token);
            token.ThrowIfCancellationRequested();
            status.Text=$"{reports.Length} crashes · {logs.Sources.Count} log sources · Times shown in local time"
                +string.Concat(data.Warnings.Concat(logs.Warnings).Select(w=>"\n"+w));
            ShowSelected();
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        catch(Exception ex) { status.Text="Could not finish reading crash history · "+ex.Message; }
        finally { if(!token.IsCancellationRequested) refresh.IsEnabled=true; }
    }

    void ShowSelected()
    {
        if(list.SelectedItem is not GameCrash crash) return;
        int index=Array.IndexOf(reports,crash);
        DateTime lower=CrashTimeline.LowerBound(crash,index+1<reports.Length?reports[index+1].Utc:null);
        var s=new StringBuilder();
        s.AppendLine($"{crash.Utc.ToLocalTime():dddd, d MMMM yyyy · HH:mm:ss.fff}");
        s.AppendLine($"Faulting module   {Value(crash.Module)}");
        s.AppendLine($"Exception   {Value(crash.Code)}{(crash.Code.Equals("c0000005",StringComparison.OrdinalIgnoreCase)?"  (access violation)":"")}");
        s.AppendLine($"Fault offset   {Value(crash.Offset)}");
        if(crash.Record.HasValue) s.AppendLine($"Application Error · Event 1000 · Record {crash.Record}");
        if(crash.Report!="") s.AppendLine("Windows Error Reporting   "+crash.Report);
        s.AppendLine().AppendLine("Pre-crash log entries");
        s.AppendLine((crash.Start==lower?"Game process started ":"Process start unavailable · search begins ")+lower.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
        s.AppendLine("Up to eight entries per source. A nearby message alone cannot establish the cause.");
        if(logs==null) s.AppendLine("\nReading captured log history…");
        else
        {
            if(!logs.Sources.Any(p=>Paths.CI.Equals(Path.GetFileName(p),"loader.log"))) s.AppendLine("\nStracker · No captured loader.log available.");
            foreach(var source in logs.Sources)
            {
                s.AppendLine().AppendLine(source);
                var lines=logs.Lines(crash,source);
                if(lines.Count==0)
                {
                    s.AppendLine("No dated entries in this window."+ (logs.Undated.Contains(source)?" Some captures have no verifiable date.":""));
                    continue;
                }
                foreach(var line in lines)
                {
                    var delta=crash.Utc-line.Utc;
                    string gap=delta.TotalSeconds<1?"within the crash second":delta.ToString(delta.TotalDays>=1?@"d\d\ hh\h\ mm\m\ ss\s":@"hh\h\ mm\m\ ss\s",CultureInfo.InvariantCulture)+" before";
                    s.AppendLine($"{line.Utc.ToLocalTime():HH:mm:ss.fff}   ·   {gap}{(line.Inferred?"   ·   clock matched to live capture":"")}");
                    s.AppendLine(line.Text);
                }
            }
        }
        detail.Text=s.ToString().TrimEnd();detail.ScrollToHome();
    }

    static string Value(string text)=>string.IsNullOrWhiteSpace(text)?"Unknown":text;
}

