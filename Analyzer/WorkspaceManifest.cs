using System.Text.Json;

// The parts of a schema 3 discovery manifest that analysis consumes.
internal sealed record WorkspaceManifest(
    int SchemaVersion,
    string Input,
    string Configuration,
    string Platform,
    string[] WorkspaceDiagnostics,
    string[] SolutionProperties,
    WorkspaceManifest.Resolution[] ReferenceResolutions,
    WorkspaceManifest.Selection[] SelectedVariants,
    WorkspaceManifest.Project[] Projects)
{
    internal sealed record Project(string Id, string Path, Evaluation[] Evaluations);
    internal sealed record Evaluation(string Id, Dictionary<string, string?> GlobalProperties, Variant[] Variants);
    internal sealed record Variant(string Id, string TargetFramework);
    internal sealed record Selection(string VariantId);
    internal sealed record Resolution(string SourceVariantId, string TargetProject, string? TargetVariantId);

    internal static WorkspaceManifest Read(string path)
    {
        var manifest = JsonSerializer.Deserialize<WorkspaceManifest>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Manifest is empty.");

        return manifest.SchemaVersion == 3
            ? manifest
            : throw new InvalidDataException($"Unsupported manifest schema: {manifest.SchemaVersion}");
    }
}
