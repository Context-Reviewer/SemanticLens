using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

// Drive real WPF controls and processes. Intercept only the browser handoff.
// The optional solutions are trusted, restored checkouts supplied by the test operator.
internal static class DesktopTests
{
    static int count;
    [STAThread]
    static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                await Exercise(args);
                Console.WriteLine($"Desktop checks: {count}; OVERALL: PASS");
                app.Shutdown(0);
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        };
        return app.Run();
    }

    static IEnumerable<FrameworkElement> Controls(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<FrameworkElement>())
        {
            yield return child;
            foreach (var nested in Controls(child)) yield return nested;
        }
    }

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine(name + " : PASS");
        count++;
    }

    static async Task Exercise(string[] args)
    {
        var analyzer = Path.GetFullPath("Analyzer");
        string state = Path.Combine(Path.GetTempPath(), "SemanticLens desktop " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(state);
        Console.WriteLine("State: " + state);
        var opened = new List<string>();
        Launcher Window()
        {
            var window = new Launcher(analyzer, state, opened.Add) { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
            window.Show();
            return window;
        }
        var window = Window();
        T Field<T>(string name) where T : FrameworkElement =>
            Controls(window).OfType<T>().Single(c => c.Name == name);
        Button Action(string name) => Controls(window).OfType<Button>().Single(c => Equals(c.Content, name));
        void Click(string name)
        {
            var button = Action(name);
            if (!button.IsEnabled) throw new Exception("Disabled: " + name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        string Status() => Field<TextBlock>("Status").Text;
        void Start(string path)
        {
            Field<ComboBox>("Input").Text = path;
            Click("Analyze");
        }
        async Task Finish()
        {
            var time = Stopwatch.StartNew();
            while (!Action("Analyze").IsEnabled && time.Elapsed.TotalMinutes < 5) await Task.Delay(100);
            Console.WriteLine($"{Status()} in {time.Elapsed.TotalSeconds:F1}s");
            if (Status() != "Workspace complete")
                Console.WriteLine(string.Join(Environment.NewLine, Controls(window).OfType<TextBox>()
                    .First(t => t.IsReadOnly).Text.Split('\n').TakeLast(5)));
            if (!Action("Analyze").IsEnabled) throw new TimeoutException();
        }

        var demo = Path.GetFullPath("examples/Demo/Demo.csproj");
        Start(Path.Combine(state, "absent.sln"));
        Check(Status().StartsWith("Select") && opened.Count == 0, "Reject missing solution");
        Start(demo);
        Check(Action("Cancel").IsEnabled && !Action("Analyze").IsEnabled, "Progress and busy controls");
        Click("Cancel");
        await Finish();
        Check(Status().Contains("cancelled") && opened.Count == 0, "Cancel without publishing");
        var fixture = Path.Combine(state, "Fixture");
        Directory.CreateDirectory(fixture);
        var solution = Path.Combine(fixture, "Test.slnx");
        File.WriteAllText(solution, "<Solution><Project Path=\"App.csproj\" /></Solution>");
        File.WriteAllText(Path.Combine(fixture, "App.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(fixture, "Code.cs"), "class App { Missing value; }");
        Start(solution);
        await Finish();
        Check(Status().StartsWith("Incomplete") && opened.Count == 1 && File.Exists(opened[0]), "Partial workspace handoff");
        File.WriteAllText(solution, "invalid solution");
        Start(solution);
        await Finish();
        Check(Status().Contains("failed") && opened.Count == 1, "Failed restore keeps previous report");
        Field<ComboBox>("Configuration").Text = "Debug";
        Field<ComboBox>("Framework").Text = "net10.0";
        Start(demo);
        await Finish();
        Check(Status() == "Workspace complete" && opened.Count == 2 && File.Exists(opened[1]), "Analyze C# project");
        string good = opened[1];
        string reports = Path.GetDirectoryName(good)!;
        Check(File.ReadAllText(Path.Combine(reports, "workspace.json")).Contains("\"Configuration\": \"Debug\""),
            "Advanced settings reach analyzer");
        window.Close();
        window = Window();
        Check(Field<ComboBox>("Library").Items.Count == 2 && Field<ComboBox>("Input").Text == demo, "Saved library and recent input");
        Click("Open");
        Check(opened.Count == 3 && opened.Last() == good, "Reopen without analysis");
        var old = Path.Combine(state, "Old report");
        Directory.CreateDirectory(old);
        foreach (string file in new[] { "workspace.json", "semantics.json" })
            File.Copy(Path.Combine(reports, file), Path.Combine(old, file));
        await window.OpenSaved(Path.Combine(old, "semantics.json"));
        Check(opened.Count == 4 && File.ReadAllText(opened.Last()).Contains("\"sources\":null"), "Import legacy report without reading current source");
        File.WriteAllText(Path.Combine(old, "workspace.json"), "{}");
        await window.OpenSaved(Path.Combine(old, "semantics.json"));
        Check(opened.Count == 4 && Status().StartsWith("Cannot open"), "Reject malformed saved manifest");
        await window.OpenSaved(Path.GetFullPath("tests/ProviderContracts/Legacy/semantics.json"));
        Check(opened.Count == 5 && File.ReadAllText(opened.Last()).Contains("Classic.Start()"), "Open accepted schema 1 report");
        Check(Action("Analyze project").IsEnabled, "Classic workflow retained");
        foreach (var path in args)
        {
            Start(Path.GetFullPath(path));
            await Finish();
            Check(Status() == "Workspace complete" && File.Exists(opened.Last()), "Solution " + path);
            Console.WriteLine($"Browser: {opened.Last()} ({new FileInfo(opened.Last()).Length} bytes)");
        }
        window.Close();
    }
}
