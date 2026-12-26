using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

internal static class Program
{
    [STAThread] static void Main() => new Application().Run(new Launcher());
}
internal sealed partial class Launcher : Window
{
    readonly string root;
    readonly string settings;
    readonly ComboBox project = new() { IsEditable = true, MinHeight = 32 };
    readonly TextBox output = new() { IsReadOnly = true, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas"), FontSize = 12, TextWrapping = TextWrapping.NoWrap };
    readonly TextBlock status = new() { Text = "Ready" }, stats = new() { TextWrapping = TextWrapping.Wrap };
    readonly CheckBox autoOpen = new() { Content = "Open browser after analysis", IsChecked = true };
    readonly ComboBox runs = new() { Width = 70, ItemsSource = Enumerable.Range(3,18), SelectedItem = 5 };
    readonly List<Button> actions = new();
    Button cancel = null!;
    Process? active;
    bool busy;
    static SolidColorBrush Color(string s) => (SolidColorBrush)new BrushConverter().ConvertFromString(s)!;
    public Launcher() : this(FindAnalyzer(), Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SemanticLens")) { }

    internal Launcher(string analyzer, string state, Action<string>? preview = null)
    {
        root = analyzer;
        settings = Path.Combine(state, "settings.json");
        library = Path.Combine(state, "Workspaces");
        showPage = preview ?? Open;
        Title = "SemanticLens | Workspace"; Width = 880; Height = Math.Min(800, SystemParameters.WorkArea.Height); MinWidth = 710; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(
            new Uri("pack://application:,,,/SemanticLens.Launcher;component/Branding/SemanticLens.ico", UriKind.Absolute));
        Background = Color("#171D27"); Foreground = Color("#E5ECF5"); FontFamily = new FontFamily("Segoe UI"); FontSize = 14;
        var style = new Style(typeof(Button)); style.Setters.Add(new Setter(Control.BackgroundProperty, Color("#29384B"))); style.Setters.Add(new Setter(Control.ForegroundProperty, Foreground)); style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(13,8,13,8))); style.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(0,0,8,8))); Resources.Add(typeof(Button),style);
        output.Background = Color("#10151D"); output.Foreground = Color("#D2E0EF"); autoOpen.Foreground = Foreground;
        var layout = new DockPanel { Margin = new Thickness(24) }; Content = layout;
        var top = new StackPanel();
        var controls = new ScrollViewer { Content = top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        SizeChanged += (_, _) => controls.MaxHeight = Math.Max(320, ActualHeight - 210);
        DockPanel.SetDock(controls,Dock.Top); layout.Children.Add(controls);
        top.Children.Add(new TextBlock { Text="SemanticLens", FontSize=26, FontWeight=FontWeights.SemiBold });
        top.Children.Add(new TextBlock { Text="C# PROJECT OR SOLUTION   ·   Choose a trusted input. Build targets can run code.", Foreground=Color("#9EB2CA"), Margin=new Thickness(0,18,0,6), FontSize=12 });
        var picker = new DockPanel(); top.Children.Add(picker); var browse = Make("Browse…", Browse); DockPanel.SetDock(browse,Dock.Right); picker.Children.Add(browse); picker.Children.Add(project);
        AddWorkspaceControls(top);
        var legacy = new StackPanel();
        top.Children.Add(new Expander { Header = "Single-project reports, tests and benchmarks", Content = legacy,
            Foreground = Foreground, Margin = new Thickness(0, 7, 0, 12) });
        var options = new WrapPanel { Margin=new Thickness(0,10,0,8) }; legacy.Children.Add(options); options.Children.Add(new TextBlock { Text="    Benchmark runs:  ", VerticalAlignment=VerticalAlignment.Center }); options.Children.Add(runs);
        var buttons = new WrapPanel(); legacy.Children.Add(buttons);
        var analyze = Make("Analyze project", () => _ = Run("Analyze.ps1", true)); analyze.Background=Color("#245A98"); buttons.Children.Add(analyze);
        buttons.Children.Add(Make("Regression tests", () => _ = Run("Test-Analyzer.ps1", false)));
        buttons.Children.Add(Make("Benchmark", () => _ = Run("Benchmark.ps1", true)));

        var links = new WrapPanel(); legacy.Children.Add(links);
        links.Children.Add(Make("Open source browser",()=>Open(Path.Combine(root,"Reports","SOURCE_BROWSER.html"))));
        links.Children.Add(Make("Reports folder",()=>Open(Path.Combine(root,"Reports"))));
        links.Children.Add(Make("Test results",()=>Open(Path.Combine(root,"Tests","Results"))));
        links.Children.Add(Make("Benchmarks",()=>Open(Path.Combine(root,"Benchmarks"))));
        stats.Margin=new Thickness(0,8,0,12); legacy.Children.Add(stats);
        top.Children.Add(new TextBlock { Text="EXECUTION OUTPUT", Foreground=Color("#9EB2CA"), FontSize=12, Margin=new Thickness(0,0,0,6) });
        var logButtons = new WrapPanel();
        top.Children.Add(logButtons);

        logButtons.Children.Add(Make("Copy output", () =>
        {
            try
            {
                Clipboard.SetText(output.Text);
                status.Text = "Execution output copied";
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }, false));

        logButtons.Children.Add(Make("Save log", () =>
        {
            var dialog = new SaveFileDialog
            {
                Filter = "Text log (*.txt)|*.txt",
                FileName = "Analyzer-" +
                    DateTime.Now.ToString("yyyyMMdd-HHmmss") +
                    ".txt"
            };

            try
            {
                if (dialog.ShowDialog() == true)
                {
                    File.WriteAllText(dialog.FileName, output.Text);
                    status.Text = "Execution log saved";
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }, false));

        logButtons.Children.Add(Make("Clear output", () =>
        {
            if (busy)
            {
                MessageBox.Show("Wait for execution to finish.");
                return;
            }

            output.Clear();
            status.Text = "Output cleared";
        }, false));

DockPanel.SetDock(status,Dock.Bottom); status.Margin=new Thickness(0,10,0,0); layout.Children.Add(status); layout.Children.Add(output);
        LoadSettings(); Refresh();
        Closing += (_,e) => { if(busy) { e.Cancel=true; MessageBox.Show("Wait for the current operation to finish, or cancel it first."); } else SaveSettings(); };
    }
    Button Make(string label, Action action, bool tracked=true) { var b=new Button{Content=label}; b.Click+=(_,_)=>action(); if(tracked) actions.Add(b); return b; }
    void Browse() { var d=new OpenFileDialog{Filter="C# projects and solutions|*.csproj;*.sln;*.slnx|C# projects|*.csproj|Solutions|*.sln;*.slnx",CheckFileExists=true}; if(d.ShowDialog()==true){project.Text=d.FileName; SaveSettings();} }
    void LoadSettings() { try { if(File.Exists(settings)) { var items=JsonSerializer.Deserialize<string[]>(File.ReadAllText(settings))??[]; foreach(var item in items) project.Items.Add(item); project.Text=items.FirstOrDefault()??""; } } catch(Exception ex){Log(ex.Message);}  }
    void SaveSettings() { try { var items=new[]{project.Text}.Concat(project.Items.Cast<string>()).Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToArray(); Directory.CreateDirectory(Path.GetDirectoryName(settings)!); File.WriteAllText(settings,JsonSerializer.Serialize(items)); var current=project.Text; project.Items.Clear(); foreach(var item in items)project.Items.Add(item); project.Text=current; } catch(Exception ex){Log(ex.Message);} }
    void Log(string s) {
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\x1B\[[0-?]*[ -/]*[@-~]", ""); output.AppendText(s+Environment.NewLine); output.ScrollToEnd(); }
    void Open(string path) { try { if(!File.Exists(path)&&!Directory.Exists(path)) throw new IOException("Not found: "+path); Process.Start(new ProcessStartInfo(path){UseShellExecute=true}); }catch(Exception ex){MessageBox.Show(ex.Message);} }
    void Refresh() { try { using var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"Reports","PIPELINE_REPORT.json"))); var r=doc.RootElement; var m=r.GetProperty("Metrics"); stats.Text=$"Last analysis: {r.GetProperty("Status")}  |  {m.GetProperty("Declarations")} declarations  |  {m.GetProperty("References")} references  |  {m.GetProperty("InvocationSites")} calls\n{r.GetProperty("Project")}"; }catch{stats.Text="No readable analysis summary yet.";} }
    async Task Run(string script,bool needsProject)
    {
        if(busy)return;
        var path=project.Text.Trim(); if(needsProject && (!File.Exists(path)||!path.EndsWith(".csproj",StringComparison.OrdinalIgnoreCase))){MessageBox.Show("Select an existing C# project first.");return;}
        var scriptPath=Path.Combine(root,script); if(!File.Exists(scriptPath)){MessageBox.Show("Missing script: "+scriptPath);return;}
        SetBusy(true, false); output.Clear(); status.Text="Running "+script; SaveSettings(); Log($"Started: {DateTime.Now:O}"); Log($"Operation: {script}"); Log($"Project: {path}");
        try {
            var psi=new ProcessStartInfo("pwsh.exe"){WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(var arg in new[]{"-NoLogo","-NoProfile","-File",scriptPath})psi.ArgumentList.Add(arg);
            if(needsProject){psi.ArgumentList.Add("-Project");psi.ArgumentList.Add(Path.GetFullPath(path));}
            if(script=="Benchmark.ps1"){psi.ArgumentList.Add("-Runs");psi.ArgumentList.Add((runs.SelectedItem??5).ToString()!);}
            using var p=new Process{StartInfo=psi}; active=p; p.Start();
            async Task Pump(StreamReader reader){while(await reader.ReadLineAsync() is string line) Log(line);}
            await Task.WhenAll(Pump(p.StandardOutput),Pump(p.StandardError),p.WaitForExitAsync());
            Log($"Finished: {DateTime.Now:O}"); Log($"Exit code: {p.ExitCode}"); status.Text=p.ExitCode==0?"Completed successfully":$"Failed or cancelled (exit {p.ExitCode})";
            if(p.ExitCode==0&&script=="Analyze.ps1"&&autoOpen.IsChecked==true)Open(Path.Combine(root,"Reports","SOURCE_BROWSER.html"));
        }catch(Exception ex){Log(ex.ToString());status.Text="Execution failed";}finally{active=null;SetBusy(false, false);Refresh();}
    }

}
