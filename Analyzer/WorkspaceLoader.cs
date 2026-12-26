using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using System.Collections.Immutable;

// Loads each variant of a discovery manifest with its own MSBuild properties and
// links them into one Roslyn solution, so symbols resolve across projects.
internal sealed class WorkspaceLoader : IDisposable
{
    internal sealed class LoadedVariant(
        string id, string projectId, string path, string framework,
        string evaluationId, Dictionary<string, string> properties, bool selected)
    {
        public string Id { get; } = id;
        public string ProjectId { get; } = projectId;
        public string Path { get; } = path;
        public string Framework { get; } = framework;
        public string EvaluationId { get; } = evaluationId;
        public Dictionary<string, string> Properties { get; } = properties;
        public bool Selected { get; } = selected;
        public ProjectId? RoslynId { get; set; }
        public SortedSet<string> Problems { get; } = new(StringComparer.Ordinal);
        public SortedSet<string> Messages { get; } = new(StringComparer.Ordinal);
    }

    private readonly AdhocWorkspace workspace = new();
    private readonly string root;
    private readonly Dictionary<string, LoadedVariant> variants = new(StringComparer.Ordinal);
    private readonly ILookup<string, string> edges;
    private SortedSet<string>? messages;

    internal Solution Solution { get; private set; }
    internal string Root => root;

    internal WorkspaceLoader(WorkspaceManifest manifest, string input)
    {
        root = Path.GetDirectoryName(input)!;
        Solution = workspace.CurrentSolution;
        workspace.RegisterWorkspaceFailedHandler(e => messages?.Add(Portable(e.Diagnostic.ToString())));

        var shared = manifest.SolutionProperties.Length > 0
            ? WorkspaceDiscovery.SolutionProperties(input)
            : [];
        var selected = manifest.SelectedVariants.Select(v => v.VariantId).ToHashSet();

        edges = manifest.ReferenceResolutions
            .Where(r => r.TargetVariantId != null)
            .ToLookup(r => r.SourceVariantId, r => r.TargetVariantId!);

        foreach (var project in manifest.Projects)
        foreach (var evaluation in project.Evaluations)
        foreach (var variant in evaluation.Variants)
        {
            var properties = new Dictionary<string, string>(shared, StringComparer.OrdinalIgnoreCase);

            foreach (var (name, value) in evaluation.GlobalProperties)
            {
                if (value == null) properties.Remove(name);
                else properties[name] = value;
            }

            if (variant.TargetFramework.Length > 0)
                properties["TargetFramework"] = variant.TargetFramework;

            variants.Add(variant.Id, new LoadedVariant(
                variant.Id, project.Id, project.Path, variant.TargetFramework,
                evaluation.Id, properties, selected.Contains(variant.Id)));
        }
    }

    // Returns loaded and failed variants, dependencies first.
    internal async Task<List<LoadedVariant>> LoadAsync(IProgress<AnalysisProgress>? progress, CancellationToken cancellation)
    {
        var order = new List<LoadedVariant>();
        var visited = new HashSet<string>();

        async Task Visit(LoadedVariant variant)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!visited.Add(variant.Id)) return;

            var dependencies = GetDependencies(variant);
            foreach (var dependency in dependencies) await Visit(dependency);

            // A path-only map cannot establish which evaluation supplied a
            // binding in this case. Do not emit an arbitrary confirmed edge.
            progress?.Report(new("Loading", $"{variant.Path} ({variant.Framework})"));
            if (variant.Problems.Count == 0) await LoadAsync(variant, dependencies);
            order.Add(variant);
        }

        foreach (var variant in variants.Values.Where(v => v.Selected)) await Visit(variant);

        // Indirect frameworks are loaded on suspicion. Keep those a build uses.
        var used = order
            .Where(v => v.RoslynId != null)
            .SelectMany(v => Solution.GetProject(v.RoslynId!)!.ProjectReferences.Select(r => r.ProjectId))
            .ToHashSet();

        return order.Where(v => v.Selected || v.RoslynId != null && used.Contains(v.RoslynId)).ToList();
    }

    // SDK projects also compile against indirect project references, each
    // resolved for the referencing project's own framework. The manifest has
    // only direct references, so the indirect ones are worked out here.
    private List<LoadedVariant> GetDependencies(LoadedVariant variant)
    {
        var chosen = new Dictionary<string, LoadedVariant>(StringComparer.Ordinal);
        var pending = new Queue<LoadedVariant>();

        foreach (string id in edges[variant.Id])
        {
            var target = variants[id];

            if (chosen.TryAdd(target.ProjectId, target)) pending.Enqueue(target);
            else if (chosen[target.ProjectId].Id != id)
                variant.Problems.Add(
                    $"Ambiguous reference to {target.Path}: {chosen[target.ProjectId].Id} and {id}.");
        }

        while (pending.TryDequeue(out var current))
        {
            foreach (string id in edges[current.Id])
            {
                var target = variants[id];
                if (chosen.ContainsKey(target.ProjectId)) continue;

                var alternatives = variants.Values
                    .Where(v => v.EvaluationId == target.EvaluationId)
                    .ToArray();
                string? nearest = WorkspaceDiscovery.NearestFramework(
                    variant.Framework, alternatives.Select(v => v.Framework));

                target = alternatives.FirstOrDefault(v => v.Framework == nearest) ?? target;
                chosen.Add(target.ProjectId, target);
                pending.Enqueue(target);
            }
        }

        chosen.Remove(variant.ProjectId);
        return chosen.Values.ToList();
    }

    private async Task LoadAsync(LoadedVariant variant, List<LoadedVariant> dependencies)
    {
        // Roslyn's map finds projects by path alone. It must never hold another
        // variant of this project, or that one is returned instead.
        var map = ProjectMap.Create();

        foreach (var dependency in dependencies)
        {
            if (dependency.RoslynId != null)
                map.Add(Solution.GetProject(dependency.RoslynId)!);
        }

        string path = Path.GetFullPath(Path.Combine(root, variant.Path));
        messages = variant.Messages;

        try
        {
            var loader = new MSBuildProjectLoader(
                workspace, ImmutableDictionary.CreateRange(StringComparer.OrdinalIgnoreCase, variant.Properties));
            var infos = await loader.LoadProjectInfoAsync(path, map);
            var info = infos.FirstOrDefault(i => i.FilePath != null && Path.GetFullPath(i.FilePath).Equals(
                path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));

            if (info == null)
            {
                variant.Problems.Add("The project could not be loaded.");
                return;
            }

            foreach (var reference in info.ProjectReferences.Where(r => !Solution.ContainsProject(r.ProjectId)))
            {
                string? missing = infos.FirstOrDefault(i => i.Id == reference.ProjectId)?.FilePath;
                variant.Problems.Add($"Project reference not linked: {(missing == null ? "unknown" : Relative(missing))}");
            }

            Solution = Solution.AddProject(info.WithProjectReferences(
                info.ProjectReferences.Where(r => Solution.ContainsProject(r.ProjectId))));
            variant.RoslynId = info.Id;
        }
        catch (Exception ex) { variant.Problems.Add(Portable(ex.Message)); }
        finally { messages = null; }
    }

    internal string Relative(string path) =>
        Path.GetRelativePath(root, path).Replace('\\', '/');

    // Keeps results independent of where the workspace is stored.
    internal string Portable(string message) =>
        message.Replace(root + Path.DirectorySeparatorChar, "").ReplaceLineEndings(" ");

    public void Dispose() => workspace.Dispose();
}
