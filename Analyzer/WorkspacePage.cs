using System.IO;
using System.Text.Json;

// Shared by report generation and the launcher's offline import of Phase 4B reports.
// Never follow source paths in a saved report or interpolate unescaped JSON into HTML.
internal static class WorkspacePage
{
    internal static string Write(string directory, string destination,
        IReadOnlyDictionary<string, string>? sources = null)
    {
        using var model = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "semantics.json")));
        var w = model.RootElement;
        var workspace = WorkspaceStore.Read(w);
        using var manifest = workspace.SchemaVersion == 1 || workspace.RequiresManifest
            ? JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "workspace.json"))) : null;
        var m = manifest?.RootElement;
        if (m is JsonElement discovery)
        {
            if (discovery.GetProperty("SchemaVersion").GetInt32() != 3 ||
                workspace.Input != discovery.GetProperty("Input").GetString() ||
                workspace.Configuration != discovery.GetProperty("Configuration").GetString() ||
                workspace.Platform != discovery.GetProperty("Platform").GetString())
                throw new InvalidDataException("Unsupported or mismatched workspace reports.");

            var ids = discovery.GetProperty("Projects").EnumerateArray()
                .SelectMany(p => p.GetProperty("Evaluations").EnumerateArray())
                .SelectMany(e => e.GetProperty("Variants").EnumerateArray())
                .Select(v => v.GetProperty("Id").GetString()).ToHashSet();
            if (workspace.Variants.Any(v => !ids.Contains(v.Id)))
                throw new InvalidDataException("Workspace variants do not match the discovery manifest.");
        }

        using var template = new StreamReader(typeof(WorkspacePage).Assembly
            .GetManifestResourceStream("WorkspaceBrowser.html")!);
        string page = template.ReadToEnd();
        const string marker = "<!--WORKSPACE-->";
        int split = page.IndexOf(marker, StringComparison.Ordinal);
        if (split < 0) throw new InvalidDataException("Missing workspace data slot.");
        string path = Path.Combine(destination, "Workspace.html");
        using (var stream = new FileStream(path + ".tmp", FileMode.CreateNew))
        {
            stream.Write(System.Text.Encoding.UTF8.GetBytes(page[..split]));
            JsonSerializer.Serialize(stream, new { w, m, sources });
            stream.Write(System.Text.Encoding.UTF8.GetBytes(page[(split + marker.Length)..]));
        }
        File.Move(path + ".tmp", path);
        return path;
    }
}
