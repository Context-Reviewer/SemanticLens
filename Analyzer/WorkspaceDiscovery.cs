using Microsoft.Build.Construction;
using Microsoft.Build.Evaluation;
using NuGet.Frameworks;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// Discovery only: evaluates trusted MSBuild inputs, never invokes build targets.
//
// Three identities are kept apart:
//   project    - the project file
//   evaluation - a project plus its effective MSBuild global properties
//   variant    - an evaluation plus a target framework
internal static class WorkspaceDiscovery
{
    // References can grow a property on every hop of a loop, for example
    // AdditionalProperties="Depth=$(Depth)x". Nothing else bounds that.
    private const int DefaultMaxEvaluations = 64;
    private const string LimitOption = "--max-evaluations=";

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Run(string[] args)
    {
        int maxEvaluations = DefaultMaxEvaluations;
        string? limit = args.LastOrDefault(a => a.StartsWith(LimitOption, StringComparison.Ordinal));
        args = args.Where(a => !a.StartsWith(LimitOption, StringComparison.Ordinal)).ToArray();

        if (args.Length is < 2 or > 5 ||
            limit != null && (!int.TryParse(limit[LimitOption.Length..], out maxEvaluations) || maxEvaluations < 1))
        {
            Console.Error.WriteLine("Usage: analyzer discover <project-or-solution> <manifest.json> [configuration] [platform] [target-framework] [--max-evaluations=<count>]");
            return 1;
        }
        try
        {
            string input = Path.GetFullPath(args[0]);
            string output = Path.GetFullPath(args[1]);
            string configuration = args.Length > 2 ? args[2] : "Debug";
            string platform = args.Length > 3 ? args[3] : "AnyCPU";
            string? requestedFramework = args.Length > 4 ? args[4] : null;
            if (!File.Exists(input)) throw new FileNotFoundException("Workspace input missing", input);
            if (File.Exists(output)) throw new IOException("Manifest destination already exists; choose a new path.");

            string root = Path.GetDirectoryName(input)!;
            string Relative(string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

            var diagnostics = new SortedSet<string>(StringComparer.Ordinal);
            var roots = new List<(string Path, Globals Globals)>();
            // Null for a project input: references then inherit everything.
            Dictionary<string, Globals>? mappings = null;
            var solution = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            switch (Path.GetExtension(input).ToLowerInvariant())
            {
                case ".csproj":
                    roots.Add((input, Globals.For(configuration, platform, solution)));
                    break;
                case ".sln" or ".slnx":
                    mappings = new Dictionary<string, Globals>(PathComparer);
                    solution = SolutionProperties(input);
                    ReadSolution(input, solution, configuration, platform, Relative, roots, mappings, diagnostics);
                    break;
                default:
                    throw new NotSupportedException("Expected .csproj, .sln or .slnx.");
            }

            var evaluations = Evaluate(roots, mappings, maxEvaluations, Relative, diagnostics);
            var byId = evaluations.ToDictionary(e => e.Id, StringComparer.Ordinal);
            var resolutions = evaluations
                .SelectMany(e => e.Variants.SelectMany(v => v.References.Select(r => Resolve(e, v, r, byId))))
                .ToArray();
            var cycles = FindCycles(evaluations, resolutions);
            var (selections, selectedVariants) = SelectRoots(
                roots.Select(r => byId[EvaluationId(ProjectId(Relative(r.Path)), r.Globals)]).ToArray(),
                evaluations, resolutions, requestedFramework);

            var projects = evaluations
                .GroupBy(e => e.ProjectId, StringComparer.Ordinal)
                .Select(g => new
                {
                    Id = g.Key,
                    g.First().Path,
                    Language = IsCSharp(g.First().Path) ? "CSharp" : "Unknown",
                    Status = g.Select(e => e.Status).Distinct().Count() == 1 ? g.First().Status : "partial",
                    Evaluations = g.Select(e => new
                    {
                        e.Id,
                        GlobalProperties = e.Globals.Specific,
                        e.Status,
                        e.Variants,
                        e.Diagnostics
                    }).ToArray()
                })
                .ToArray();

            var assemblyCollisions = evaluations
                .SelectMany(e => e.Variants.Select(v => new { Id = e.ProjectId, e.Path, v.AssemblyName }))
                .Where(v => v.AssemblyName.Length > 0)
                .GroupBy(v => v.AssemblyName, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Select(v => v.Id).Distinct().Count() > 1)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new { AssemblyName = g.Key, Projects = g.Select(v => new { v.Id, v.Path }).Distinct().OrderBy(v => v.Path, StringComparer.Ordinal).ToArray() })
                .ToArray();

            var manifest = new
            {
                SchemaVersion = 3,
                Input = Relative(input),
                Configuration = configuration,
                Platform = platform,
                SolutionProperties = solution.Keys.Order(StringComparer.Ordinal),
                SelectionStatus = selections.All(s => s.Status == "selected") ? "selected" : "incomplete",
                WorkspaceDiagnostics = diagnostics,
                DependencyCycles = cycles,
                AssemblyNameCollisions = assemblyCollisions,
                RootSelections = selections,
                SelectedVariants = selectedVariants,
                ReferenceResolutions = resolutions,
                Projects = projects
            };
            using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(stream, manifest, new JsonSerializerOptions { WriteIndented = true });

            return cycles.Count > 0 || diagnostics.Count > 0 ||
                evaluations.Any(e => e.Status != "evaluated") ||
                resolutions.Any(r => r.TargetFramework == null) ||
                selections.Any(s => s.Status != "selected") ? 2 : 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }

    // Global properties a solution build passes to every project.
    internal static Dictionary<string, string> SolutionProperties(string input) =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["BuildingSolutionFile"] = "true",
            ["SolutionDir"] = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(input)!) + Path.DirectorySeparatorChar,
            ["SolutionExt"] = Path.GetExtension(input),
            ["SolutionFileName"] = Path.GetFileName(input),
            ["SolutionName"] = Path.GetFileNameWithoutExtension(input),
            ["SolutionPath"] = input
        };

    private static void ReadSolution(
        string input,
        Dictionary<string, string> properties,
        string configuration,
        string platform,
        Func<string, string> relative,
        List<(string, Globals)> roots,
        Dictionary<string, Globals> mappings,
        SortedSet<string> diagnostics)
    {
        static string Normalize(string value) => value.Replace(" ", "");

        var solution = SolutionFile.Parse(input);
        var selected = solution.SolutionConfigurations.FirstOrDefault(c =>
            c.ConfigurationName.Equals(configuration, StringComparison.OrdinalIgnoreCase) &&
            Normalize(c.PlatformName).Equals(Normalize(platform), StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException("Solution configuration/platform not found.");

        foreach (var entry in solution.ProjectsInOrder)
        {
            if (entry.ProjectType == SolutionProjectType.SolutionFolder) continue;

            string path = Path.GetFullPath(entry.AbsolutePath);

            if (entry.ProjectConfigurations.TryGetValue(selected.FullName, out var mapping))
                mappings[path] = Globals.For(mapping.ConfigurationName, Normalize(mapping.PlatformName), properties);
            else
                diagnostics.Add($"No solution configuration mapping: {relative(path)}");

            roots.Add((path, mappings.GetValueOrDefault(path) ?? Globals.For(configuration, platform, properties)));
        }
    }

    private static List<Evaluation> Evaluate(
        List<(string Path, Globals Globals)> roots,
        Dictionary<string, Globals>? mappings,
        int maxEvaluations,
        Func<string, string> relative,
        SortedSet<string> diagnostics)
    {
        var results = new List<Evaluation>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var pending = new Queue<(string Path, Globals Globals)>();

        // Returns null when the project already has too many evaluations.
        string? Enqueue(string path, Globals globals)
        {
            string project = ProjectId(relative(path));
            string id = EvaluationId(project, globals);
            if (seen.Contains(id)) return id;

            int count = counts.GetValueOrDefault(project);
            if (count >= maxEvaluations)
            {
                diagnostics.Add($"Evaluation limit ({maxEvaluations}) reached: {relative(path)}");
                return null;
            }

            counts[project] = count + 1;
            seen.Add(id);
            pending.Enqueue((path, globals));
            return id;
        }

        foreach (var (path, globals) in roots) Enqueue(path, globals);

        using var collection = new ProjectCollection();

        while (pending.TryDequeue(out var next))
        {
            var (path, globals) = next;
            var variants = new List<Variant>();
            var errors = new List<string>();
            string projectId = ProjectId(relative(path));
            string evaluationId = EvaluationId(projectId, globals);
            bool multiTargeted = false;
            string status = "evaluated";

            if (!File.Exists(path)) status = "missing";
            else if (!IsCSharp(path)) status = "unsupported";
            else
            {
                try
                {
                    var outer = collection.LoadProject(path, globals.ToDictionary(), null);
                    var frameworks = outer.GetPropertyValue("TargetFrameworks")
                        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    multiTargeted = frameworks.Length > 0;
                    if (!multiTargeted) frameworks = [outer.GetPropertyValue("TargetFramework")];

                    foreach (string framework in frameworks.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
                    {
                        try
                        {
                            var project = outer;
                            if (multiTargeted)
                            {
                                var properties = globals.ToDictionary();
                                properties["TargetFramework"] = framework;
                                project = collection.LoadProject(path, properties, null);
                            }

                            var references = project.GetItems("ProjectReference")
                                .Select(item => ReadReference(item, globals, mappings, relative, Enqueue))
                                .OrderBy(r => r.Path, StringComparer.Ordinal)
                                .ThenBy(r => r.TargetEvaluationId, StringComparer.Ordinal)
                                .ThenBy(r => r.RequestedFramework, StringComparer.Ordinal)
                                .ThenBy(r => r.ReferenceOutputAssembly, StringComparer.Ordinal)
                                .ToArray();

                            variants.Add(new Variant(
                                Hash($"{evaluationId}\n{framework}"),
                                framework,
                                IsSupported(framework, project.GetPropertyValue("NETCoreAppMaximumVersion")),
                                project.GetPropertyValue("AssemblyName"),
                                references));
                        }
                        catch (Exception ex) { errors.Add($"{framework}: {ex.Message}"); }
                    }
                    if (errors.Count > 0) status = variants.Count > 0 ? "partial" : "failed";
                }
                catch (Exception ex) { status = "failed"; errors.Add(ex.Message); }
            }

            results.Add(new Evaluation(
                evaluationId, projectId, relative(path), globals, multiTargeted,
                status, variants.ToArray(), errors.ToArray()));
        }

        return results
            .OrderBy(e => e.Path, StringComparer.Ordinal)
            .ThenBy(e => e.Globals.Key, StringComparer.Ordinal)
            .ToList();
    }

    // Follows the MSBuild task call in Microsoft.Common.CurrentVersion.targets:
    // inherited properties, then Properties or Set*, then AdditionalProperties.
    // Removals are applied last and win over every assignment.
    private static Reference ReadReference(
        ProjectItem item,
        Globals inherited,
        Dictionary<string, Globals>? mappings,
        Func<string, string> relative,
        Func<string, Globals, string?> enqueue)
    {
        string path = Path.GetFullPath(item.GetMetadataValue("FullPath"));
        string Metadata(string name) => item.GetMetadataValue(name);

        string setConfiguration = Metadata("SetConfiguration");
        string setPlatform = Metadata("SetPlatform");
        string removed = Metadata("UndefineProperties") + ";" + Metadata("GlobalPropertiesToRemove");

        if (mappings != null)
        {
            // A solution replaces these for its own projects. For others it
            // removes them, so the project falls back to its own defaults.
            if (mappings.TryGetValue(path, out var mapped))
            {
                setConfiguration = $"Configuration={mapped.Values["Configuration"]}";
                setPlatform = $"Platform={mapped.Values["Platform"]}";
            }
            else removed += ";Configuration;Platform";
        }

        var values = new SortedDictionary<string, string>(inherited.Values, StringComparer.OrdinalIgnoreCase);
        string setFramework = Metadata("SetTargetFramework");
        string replacement = Metadata("Properties");
        string additional = Metadata("AdditionalProperties");
        string[] assignments = replacement.Length > 0
            ? [replacement, additional]
            : [setConfiguration, setPlatform, setFramework, additional];

        string? evaluationId = null;
        string? framework = null;
        string status = "resolved";

        if (assignments.All(text => TryAssign(values, text)))
        {
            foreach (string name in removed.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                values.Remove(name);

            // The framework selects a variant; it is not part of the evaluation.
            if (values.Remove("TargetFramework", out var requested)) framework = requested;

            evaluationId = enqueue(path, new Globals(values, inherited.Solution));
            if (evaluationId == null) status = "evaluation-limit-reached";
        }
        else status = "metadata-override-invalid";

        return new Reference(
            relative(path), evaluationId, framework, setFramework.Length > 0,
            status, Metadata("ReferenceOutputAssembly"));
    }

    // Matches MSBuild's own parsing: text without '=' continues the previous
    // value, and is an error when there is no previous value.
    private static bool TryAssign(SortedDictionary<string, string> values, string text)
    {
        string? name = null;

        foreach (string segment in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = segment.IndexOf('=');

            if (equals >= 0)
            {
                name = segment[..equals].Trim();
                if (name.Length == 0) return false;
                values[name] = segment[(equals + 1)..].Trim();
            }
            else if (name != null) values[name] += ";" + segment.Trim();
            else if (segment.Trim().Length > 0) return false;
        }

        return true;
    }

    private static Resolution Resolve(
        Evaluation source,
        Variant variant,
        Reference reference,
        Dictionary<string, Evaluation> evaluations)
    {
        Variant? chosen = null;
        string status = reference.Status;

        if (reference.TargetEvaluationId != null)
        {
            var target = evaluations[reference.TargetEvaluationId];

            // A single-target project ignores a framework from
            // AdditionalProperties; only SetTargetFramework forces one.
            string? requested = target.MultiTargeted || reference.ForcesFramework
                ? reference.RequestedFramework
                : null;

            if (target.Variants.Length == 0) status = "unavailable";
            else if (requested != null)
            {
                chosen = target.Variants.FirstOrDefault(t => t.TargetFramework.Equals(requested, StringComparison.OrdinalIgnoreCase));
                status = chosen == null ? "metadata-framework-unavailable" : "metadata-framework-selected";
            }
            else if (variant.TargetFramework.Length == 0 || target.Variants.Any(t => t.TargetFramework.Length == 0))
                status = "framework-unknown";
            else
            {
                var from = ParseFramework(variant.TargetFramework);
                var candidates = target.Variants
                    .Select(t => (Variant: t, Framework: ParseFramework(t.TargetFramework)))
                    .Where(t => !t.Framework.IsUnsupported)
                    .ToArray();

                if (from.IsUnsupported) status = "framework-unknown";
                else
                {
                    var nearest = new FrameworkReducer().GetNearest(from, candidates.Select(t => t.Framework));
                    if (nearest != null) chosen = candidates.First(t => t.Framework.Equals(nearest)).Variant;
                    status = chosen == null ? "incompatible" : "compatible";
                }
            }
        }

        return new Resolution(
            source.Path, source.Id, variant.Id, variant.TargetFramework,
            reference.Path, reference.TargetEvaluationId, chosen?.Id, chosen?.TargetFramework, status);
    }

    // Projects that nothing in the solution references choose first. A project
    // they reference then uses the framework they resolve to, so the selection
    // does not mix unrelated frameworks of the same library.
    private static (Selection[], SelectedVariant[]) SelectRoots(
        Evaluation[] roots,
        List<Evaluation> evaluations,
        Resolution[] resolutions,
        string? requested)
    {
        var projects = evaluations.ToDictionary(e => e.Id, e => e.ProjectId);
        var edges = resolutions
            .Where(r => r.TargetVariantId != null)
            .ToLookup(r => r.SourceVariantId, r => r.TargetVariantId!);
        var referenced = resolutions
            .Where(r => r.TargetEvaluationId != null && projects[r.SourceEvaluationId] != projects[r.TargetEvaluationId])
            .Select(r => r.TargetEvaluationId!)
            .ToHashSet();

        var reached = new HashSet<string>();
        var selections = new List<Selection>();

        foreach (var root in roots
            .OrderBy(e => referenced.Contains(e.Id))
            .ThenBy(e => e.Path, StringComparer.Ordinal))
        {
            var selection = SelectRoot(root, requested, reached);
            selections.Add(selection);

            var pending = new Stack<string>();
            if (selection.VariantId != null) pending.Push(selection.VariantId);

            while (pending.TryPop(out var variant))
            {
                if (!reached.Add(variant)) continue;
                foreach (string next in edges[variant]) pending.Push(next);
            }
        }

        return (
            selections.OrderBy(s => s.Path, StringComparer.Ordinal).ToArray(),
            evaluations
                .SelectMany(e => e.Variants
                    .Where(v => reached.Contains(v.Id))
                    .Select(v => new SelectedVariant(e.Path, v.TargetFramework, e.Id, v.Id)))
                .ToArray());
    }

    private static Selection SelectRoot(Evaluation root, string? requested, HashSet<string> reached)
    {
        Selection Result(Variant? variant, string status, string? reason) =>
            new(root.Path, root.Id, variant?.Id, variant?.TargetFramework, status, reason);

        if (root.Variants.Length == 0) return Result(null, "unavailable", null);

        Variant? chosen;
        string reason;

        if (requested != null)
        {
            chosen = root.Variants.FirstOrDefault(v => v.TargetFramework.Equals(requested, StringComparison.OrdinalIgnoreCase));
            if (chosen == null) return Result(null, "requested-framework-unavailable", null);
            reason = "requested";
        }
        else if (root.Variants.Length == 1)
        {
            chosen = root.Variants[0];
            reason = "only-framework";
        }
        else if (Newest(root.Variants.Where(v => reached.Contains(v.Id))) is { } used)
        {
            chosen = used;
            reason = "referenced-by-selected";
        }
        else
        {
            chosen = Newest(root.Variants)!;
            reason = "newest-supported";
        }

        return chosen.SupportedBySdk
            ? Result(chosen, "selected", reason)
            : Result(chosen, "unsupported-by-sdk", reason);
    }

    // .NET first, then .NET Standard, then others such as .NET Framework.
    private static Variant? Newest(IEnumerable<Variant> variants) => variants
        .Select(v => (Variant: v, Framework: ParseFramework(v.TargetFramework)))
        .OrderByDescending(v => v.Variant.SupportedBySdk)
        .ThenByDescending(v => v.Framework.Framework switch
        {
            FrameworkConstants.FrameworkIdentifiers.NetCoreApp => 2,
            FrameworkConstants.FrameworkIdentifiers.NetStandard => 1,
            _ => 0
        })
        .ThenByDescending(v => v.Framework.Version)
        .ThenBy(v => v.Framework.HasPlatform)
        .ThenBy(v => v.Variant.TargetFramework, StringComparer.Ordinal)
        .Select(v => v.Variant)
        .FirstOrDefault();

    // The SDK rejects newer .NET versions than its own (NETSDK1045).
    private static bool IsSupported(string framework, string maximum)
    {
        var parsed = ParseFramework(framework);

        return parsed.Framework != FrameworkConstants.FrameworkIdentifiers.NetCoreApp ||
            !Version.TryParse(maximum, out var limit) ||
            (parsed.Version.Major, parsed.Version.Minor).CompareTo((limit.Major, limit.Minor)) <= 0;
    }

    internal static string? NearestFramework(string source, IEnumerable<string> frameworks)
    {
        var from = ParseFramework(source);
        var candidates = frameworks
            .Select(f => (Name: f, Framework: ParseFramework(f)))
            .Where(f => !f.Framework.IsUnsupported)
            .ToArray();
        if (from.IsUnsupported) return null;

        var nearest = new FrameworkReducer().GetNearest(from, candidates.Select(f => f.Framework));
        return nearest == null ? null : candidates.First(f => f.Framework.Equals(nearest)).Name;
    }

    private static NuGetFramework ParseFramework(string framework) =>
        framework.Length == 0 ? NuGetFramework.UnsupportedFramework : NuGetFramework.ParseFolder(framework);

    // Works on variants: a project may legitimately reach another evaluation
    // of itself, which MSBuild builds separately.
    private static List<string[]> FindCycles(List<Evaluation> evaluations, Resolution[] resolutions)
    {
        var multiple = evaluations.GroupBy(e => e.ProjectId).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var names = evaluations
            .SelectMany(e => e.Variants.Select(v => (v.Id, Name: $"{e.Path} [{v.TargetFramework}]" +
                (multiple.Contains(e.ProjectId) ? $" {{{e.Globals.Key}}}" : ""))))
            .ToDictionary(v => v.Id, v => v.Name);
        var edges = resolutions
            .Where(r => r.TargetVariantId != null)
            .ToLookup(r => r.SourceVariantId, r => r.TargetVariantId!);

        var active = new HashSet<string>();
        var finished = new HashSet<string>();
        var trail = new List<string>();
        var cycles = new List<string[]>();

        void Visit(string node)
        {
            if (finished.Contains(node)) return;
            if (!active.Add(node))
            {
                cycles.Add(trail.Skip(trail.IndexOf(node)).Append(node).Select(n => names[n]).ToArray());
                return;
            }
            trail.Add(node);
            foreach (string next in edges[node]) Visit(next);
            trail.RemoveAt(trail.Count - 1);
            active.Remove(node);
            finished.Add(node);
        }

        foreach (var edge in edges) Visit(edge.Key);
        return cycles;
    }

    private static bool IsCSharp(string path) =>
        Path.GetExtension(path).Equals(".csproj", StringComparison.OrdinalIgnoreCase);

    // The same file can be spelled with different casing on Windows.
    private static string ProjectId(string relativePath) =>
        Hash(OperatingSystem.IsWindows() ? relativePath.ToLowerInvariant() : relativePath);

    private static string EvaluationId(string projectId, Globals globals) =>
        Hash($"{projectId}\n{globals.Canonical}");

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    // Solution properties hold absolute paths and are the same everywhere, so
    // only departures from them count toward display and identity. This keeps
    // evaluation IDs independent of where the workspace is stored.
    private sealed class Globals
    {
        public Globals(SortedDictionary<string, string> values, Dictionary<string, string> solution)
        {
            Values = values;
            Solution = solution;

            foreach (var (name, value) in values)
            {
                if (!solution.TryGetValue(name, out var shared) || shared != value) Specific[name] = value;
            }

            foreach (string name in solution.Keys)
            {
                if (!values.ContainsKey(name)) Specific[name] = null;
            }

            Key = string.Join(";", Specific.Select(p => p.Value == null ? $"{p.Key} removed" : $"{p.Key}={p.Value}"));

            // Names ignore case, values do not, and JSON quoting keeps
            // separators inside values from causing collisions.
            Canonical = JsonSerializer.Serialize(
                Specific.Select(p => new[] { p.Key.ToUpperInvariant(), p.Value }));
        }

        public SortedDictionary<string, string> Values { get; }
        public Dictionary<string, string> Solution { get; }

        // A null value is a solution property that was removed.
        public SortedDictionary<string, string?> Specific { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string Key { get; }
        public string Canonical { get; }

        public Dictionary<string, string> ToDictionary() => new(Values, StringComparer.OrdinalIgnoreCase);

        public static Globals For(string configuration, string platform, Dictionary<string, string> solution) =>
            new(new SortedDictionary<string, string>(solution, StringComparer.OrdinalIgnoreCase)
            {
                ["Configuration"] = configuration,
                ["Platform"] = platform
            }, solution);
    }

    private sealed record Evaluation(string Id, string ProjectId, string Path, Globals Globals, bool MultiTargeted, string Status, Variant[] Variants, string[] Diagnostics);
    private sealed record Variant(string Id, string TargetFramework, bool SupportedBySdk, string AssemblyName, Reference[] References);
    private sealed record Reference(string Path, string? TargetEvaluationId, string? RequestedFramework, bool ForcesFramework, string Status, string ReferenceOutputAssembly);
    private sealed record Resolution(string SourceProject, string SourceEvaluationId, string SourceVariantId, string SourceFramework, string TargetProject, string? TargetEvaluationId, string? TargetVariantId, string? TargetFramework, string Status);
    private sealed record Selection(string Path, string EvaluationId, string? VariantId, string? TargetFramework, string Status, string? Reason);
    private sealed record SelectedVariant(string Path, string TargetFramework, string EvaluationId, string VariantId);
}
