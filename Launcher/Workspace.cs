using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("WorkspaceDesktopTests")]

internal sealed partial class Launcher
{
    readonly string library;
    readonly Action<string> showPage;
    readonly ComboBox configuration = Choice("Release", "Debug");
    readonly ComboBox platform = Choice("AnyCPU", "x64", "x86", "ARM64");
    readonly ComboBox framework = Choice("Automatic");
    readonly CheckBox restore = new() { Content = "Restore dependencies", IsChecked = true };
    readonly ComboBox saved = new() { MinHeight = 31, DisplayMemberPath = "Name" };
    readonly ProgressBar progress = new() { Height = 3, Visibility = Visibility.Hidden };
    bool cancelled;

    static string FindAnalyzer()
    {
        var installed = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../.."));
        return File.Exists(Path.Combine(installed, "Analyze.ps1")) ? installed :
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Analyzer"));
    }

    static ComboBox Choice(params string[] values) => new()
    {
        ItemsSource = values, IsEditable = true, SelectedIndex = 0,
        Width = 134, MinHeight = 28, Margin = new Thickness(0, 4, 14, 0)
    };

    void AddWorkspaceControls(StackPanel top)
    {
        project.Name = "Input";
        status.Name = "Status";
        saved.Name = "Library";
        autoOpen.Name = "AutoOpen";
        var options = new WrapPanel { Margin = new Thickness(0, 6, 0, 10) };
        void Option(string title, ComboBox field)
        {
            field.Name = title;
            var group = new StackPanel();
            group.Children.Add(new TextBlock { Text = title });
            group.Children.Add(field);
            options.Children.Add(group);
        }
        Option("Configuration", configuration);
        Option("Platform", platform);
        Option("Framework", framework);
        framework.ToolTip = "Automatic selects compatible targets. Type an exact framework such as net8.0 to require it on every root.";
        restore.Foreground = Foreground;
        restore.VerticalAlignment = VerticalAlignment.Bottom;
        options.Children.Add(restore);
        top.Children.Add(new Expander { Header = "Analysis options", Content = options, Foreground = Foreground });
        var row = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var analyze = Make("Analyze", () => _ = AnalyzeWorkspace());
        analyze.Background = Color("#1967B8");
        analyze.MinWidth = 128;
        row.Children.Add(analyze);
        cancel = Make("Cancel", CancelWorkspace, false);
        cancel.IsEnabled = false;
        row.Children.Add(cancel);
        autoOpen.Margin = new Thickness(8, 9, 0, 0);
        row.Children.Add(autoOpen);
        top.Children.Add(row);
        top.Children.Add(progress);
        top.Children.Add(new TextBlock { Text = "SAVED WORKSPACES", Foreground = Color("#9EB2CA"),
            Margin = new Thickness(0, 10, 0, 6), FontSize = 12 });
        var shelf = new DockPanel();
        void ShelfButton(string label, Action action)
        {
            var button = Make(label, action);
            DockPanel.SetDock(button, Dock.Right);
            shelf.Children.Add(button);
        }
        ShelfButton("Import…", Import);
        ShelfButton("Folder", () => { if (saved.SelectedItem is DirectoryInfo d) Open(d.FullName); });
        ShelfButton("Open", () =>
        {
            if (saved.SelectedItem is DirectoryInfo d) showPage(Path.Combine(d.FullName, "Workspace.html"));
            else status.Text = "Select a saved workspace or import a report first.";
        });
        shelf.Children.Add(saved);
        top.Children.Add(shelf);
        RefreshLibrary();
    }

    void RefreshLibrary()
    {
        try
        {
            if (!Directory.Exists(library)) return;
            saved.ItemsSource = new DirectoryInfo(library).EnumerateDirectories()
                .Where(d => !d.Name.StartsWith('.') && File.Exists(Path.Combine(d.FullName, "Workspace.html")))
                .OrderByDescending(d => d.Name, StringComparer.Ordinal).ToArray();
            saved.SelectedIndex = 0;
        }
        catch (Exception ex) { Log(ex.Message); }
    }

    string Destination(string input, string state) => Path.Combine(library,
        $"{DateTime.Now:yyyy-MM-dd HH.mm.ss}  {Path.GetFileName(input)}  [{state}]  {Guid.NewGuid().ToString("N")[..6]}");

    void Import()
    {
        var dialog = new OpenFileDialog { Filter = "Saved workspace|Workspace.html;semantics.json;workspace.json" };
        if (dialog.ShowDialog() == true) _ = OpenSaved(dialog.FileName);
    }

    internal async Task OpenSaved(string file)
    {
        if (busy) return;
        SetBusy(true, false);
        try
        {
            string directory = Path.GetDirectoryName(file)!;
            string page = Path.Combine(directory, "Workspace.html");
            if (!File.Exists(page))
            {
                status.Text = "Opening previous analysis…";
                var target = Destination(directory, "Imported");
                Directory.CreateDirectory(target);
                page = await Task.Run(() => WorkspacePage.Write(directory, target));
                RefreshLibrary();
            }
            showPage(page);
            status.Text = "Opened saved workspace";
        }
        catch (Exception ex) { Log(ex.Message); status.Text = "Cannot open workspace. Check the report files."; }
        finally { SetBusy(false, false); }
    }

    void SetBusy(bool running, bool cancellable)
    {
        busy = running;
        foreach (var b in actions) b.IsEnabled = !running;
        foreach (var c in new Control[] { project, configuration, platform, framework, restore, autoOpen, saved, runs })
            c.IsEnabled = !running;
        cancel.IsEnabled = running && cancellable;
        progress.IsIndeterminate = running;
        progress.Visibility = running ? Visibility.Visible : Visibility.Hidden;
    }

    void CancelWorkspace()
    {
        try
        {
            cancelled = true;
            status.Text = "Cancelling…";
            cancel.IsEnabled = false;
            if (active is { HasExited: false }) active.Kill(entireProcessTree: true);
        }
        catch (Exception ex) { Log(ex.Message); }
    }

    async Task<int> Step(string message, params string[] arguments)
    {
        if (cancelled) throw new OperationCanceledException();
        status.Text = message;
        Log(message);
        var info = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException("Could not start dotnet.");
        active = process;
        async Task Pump(StreamReader reader)
        {
            while (await reader.ReadLineAsync() is string line) Log(line);
        }
        try
        {
            await Task.WhenAll(Pump(process.StandardOutput), Pump(process.StandardError), process.WaitForExitAsync());
            if (cancelled) throw new OperationCanceledException();
            return process.ExitCode;
        }
        finally { active = null; }
    }

    void ClearStage(string? stage)
    {
        if (stage == null || !Directory.Exists(stage)) return;
        try
        {
            // Only our own unpublished files, never a selected report folder.
            foreach (var file in new[] { "workspace.json", "semantics.json", "Workspace.html.tmp", "Workspace.html" })
                File.Delete(Path.Combine(stage, file));
            Directory.Delete(stage);
        }
        catch (Exception ex) { Log($"Could not clear unfinished report at {stage}: {ex.Message}"); }
    }

    async Task AnalyzeWorkspace()
    {
        if (busy) return;
        string input = project.Text.Trim().Trim('"');
        if (!File.Exists(input) || Path.GetExtension(input).ToLowerInvariant() is not (".csproj" or ".sln" or ".slnx"))
        {
            status.Text = "Select an existing C# project or solution.";
            return;
        }
        string? stage = null;
        cancelled = false;
        SetBusy(true, true);
        output.Clear();
        SaveSettings();
        try
        {
            input = Path.GetFullPath(input);
            Log(input);
            string config = configuration.Text.Trim(), cpu = platform.Text.Trim(), target = framework.Text.Trim();
            if (config == "") config = "Release";
            if (cpu == "") cpu = "AnyCPU";
            if (await Step("Preparing analyzer…", "build", "SemanticLens.Analyzer.csproj", "-c", "Release", "--nologo") != 0)
                throw new IOException("Analyzer build failed. Check the .NET 10 SDK and log.");
            if (restore.IsChecked == true && await Step("Restoring dependencies…", "restore", input,
                    "-p:Configuration=" + config, "-p:Platform=" + (cpu == "AnyCPU" && !input.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ? "Any CPU" : cpu)) != 0)
                throw new IOException("Restore failed. Check the log or disable restore to inspect available results.");
            Directory.CreateDirectory(library);
            stage = Path.Combine(library, ".pending-" + Guid.NewGuid().ToString("N"));
            List<string> args = [Path.Combine(root, "bin/Release/net10.0/SemanticLens.Analyzer.dll"),
                "analyze-workspace", input, stage, config, cpu];
            if (target.Length > 0 && !target.Equals("Automatic", StringComparison.OrdinalIgnoreCase)) args.Add(target);
            int code = await Step("Analyzing workspace…", args.ToArray());
            if (code is not (0 or 2) || !File.Exists(Path.Combine(stage, "Workspace.html")))
                throw new IOException("Analysis failed. See the execution log.");
            var folder = Destination(input, code == 0 ? "Complete" : "Incomplete");
            Directory.Move(stage, folder);
            stage = null;
            RefreshLibrary();
            saved.SelectedItem = saved.Items.Cast<DirectoryInfo>().FirstOrDefault(d => d.FullName == folder);
            Log(folder);
            status.Text = code == 0 ? "Workspace complete" : "Incomplete workspace — review diagnostics before relying on results.";
            if (autoOpen.IsChecked == true) showPage(Path.Combine(folder, "Workspace.html"));
        }
        catch (OperationCanceledException) { status.Text = "Analysis cancelled"; Log(status.Text); }
        catch (Exception ex) { status.Text = ex.Message; Log(ex.ToString()); }
        finally { ClearStage(stage); SetBusy(false, false); }
    }
}
