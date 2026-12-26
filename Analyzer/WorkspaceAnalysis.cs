using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Operations;
using System.Text.Json;

// Analyzes every selected variant of a workspace and merges the results into
// one technology-independent model.
internal static class WorkspaceAnalysis
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args.Length is < 2 or > 5)
        {
            Console.Error.WriteLine("Usage: analyzer analyze-workspace <project-or-solution> <new-output-directory> [configuration] [platform] [target-framework]");
            return 1;
        }

        try
        {
            string input = Path.GetFullPath(args[0]);
            string output = Path.GetFullPath(args[1]);

            if (Directory.Exists(output) || File.Exists(output))
                throw new IOException("Output already exists; choose a new path.");
            Directory.CreateDirectory(output);

            string manifestPath = Path.Combine(output, "workspace.json");
            Console.WriteLine("Discovering projects and configurations…");
            int discovery = WorkspaceDiscovery.Run([input, manifestPath, .. args[2..]]);
            if (discovery == 1) return 1;

            var manifest = WorkspaceManifest.Read(manifestPath);
            using var loader = new WorkspaceLoader(manifest, input);
            var variants = await loader.LoadAsync();
            Console.WriteLine($"Resolving symbols across {variants.Count} variants…");
            var result = await new Session(loader, variants).AnalyzeAsync(manifest, discovery == 0);

            using (var stream = new FileStream(
                Path.Combine(output, "semantics.json"), FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(stream, result);

            Console.WriteLine("Saving workspace and source snapshots…");
            var sources = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var variant in variants.Where(v => v.RoslynId != null))
            foreach (var document in loader.Solution.GetProject(variant.RoslynId!)!.Documents)
            {
                if (document.FilePath == null) continue;
                var file = loader.Relative(document.FilePath);
                if (!sources.ContainsKey(file)) sources.Add(file, (await document.GetTextAsync()).ToString());
            }
            WorkspacePage.Write(output, output, sources);

            Console.WriteLine($"Projects: {result.Projects.Length}; variants: {result.Variants.Length}");
            Console.WriteLine($"Workspace entities: {result.Summary.WorkspaceEntities}; external: {result.Summary.ExternalEntities}");
            Console.WriteLine($"Relations: {result.Summary.Relations}; cross-project: {result.Summary.CrossProjectRelations}");
            Console.WriteLine($"Status: {result.Status}");

            foreach (var variant in result.Variants.Where(v => v.Status != "analyzed"))
                Console.WriteLine($"  {result.Projects.First(p => p.Id == variant.ProjectId).Path} [{variant.TargetFramework}]: {variant.Status}");

            return result.Status == "complete" ? 0 : 2;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        finally { SymbolIdentity.Scope = null; }
    }

    private sealed class Unit(
        int index, WorkspaceLoader.LoadedVariant variant, Project project, Compilation compilation)
    {
        public int Index { get; } = index;
        public WorkspaceLoader.LoadedVariant Variant { get; } = variant;
        public Project Project { get; } = project;
        public Compilation Compilation { get; } = compilation;
        public INamedTypeSymbol[] Types { get; set; } = [];
        // Project identity to the one variant of it this unit runs with.
        public Dictionary<string, Unit> Closure { get; } = new(StringComparer.Ordinal);
        public int Errors { get; set; }
    }

    private sealed record EntityInfo(
        string Origin, string? ProjectId, string Assembly, string? ExternalIdentity, string Kind, string Name, string Signature);

    private sealed record Issue(
        string Kind, string Status, string Reason, string Text, string Source,
        string File, int Line, int Column, int Variant, string[] Candidates);

    private sealed record Candidate(string Target, DispatchWitness[] Witnesses);

    private readonly record struct RelationKey(
        string Kind, string Source, string Target, string Detail,
        string File, int Line, int Column, int? DispatchSet);

    private sealed class Session(
        WorkspaceLoader loader, List<WorkspaceLoader.LoadedVariant> variants) : IIdentityScope
    {
        private readonly Dictionary<IAssemblySymbol, string> owners = new(SymbolEqualityComparer.Default);
        private readonly SortedDictionary<string, SortedSet<string>> external = new(StringComparer.Ordinal);
        private readonly Dictionary<string, EntityInfo> observed = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Declaration> declared = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Id, string File, int Start, int End), SortedSet<int>> locations = [];
        private readonly Dictionary<RelationKey, SortedSet<int>> relations = [];
        private readonly List<Issue> issues = [];
        private readonly List<(string Declared, Candidate[] Candidates)> sets = [];
        private readonly Dictionary<string, int> setIndex = new(StringComparer.Ordinal);

        // A project keeps one identity across frameworks and configurations.
        // External references use the complete assembly identity.
        string IIdentityScope.GetAssemblyKey(IAssemblySymbol? assembly) =>
            assembly == null ? ""
                : owners.TryGetValue(assembly, out var project) ? $"project:{project}"
                : $"external:{assembly.Identity}";

        string IIdentityScope.GetPath(string path) => loader.Relative(path);

        void IIdentityScope.Observe(string id, ISymbol symbol)
        {
            if (observed.ContainsKey(id)) return;

            var assembly = symbol as IAssemblySymbol ?? symbol.ContainingAssembly;
            string? project = null;
            string origin = assembly == null || symbol is INamespaceSymbol ? "shared"
                : owners.TryGetValue(assembly, out project) ? "workspace"
                : "external";

            if (origin == "external")
            {
                if (!external.TryGetValue(assembly!.Name, out var versions))
                    external.Add(assembly.Name, versions = new SortedSet<string>(StringComparer.Ordinal));
                versions.Add(assembly.Identity.Version.ToString());
            }

            observed.Add(id, new EntityInfo(
                origin, project, origin == "shared" ? "" : assembly!.Name,
                origin == "external" ? assembly!.Identity.ToString() : null, symbol.Kind.ToString(), symbol.Name,
                symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)));
        }

        internal async Task<SemanticWorkspace> AnalyzeAsync(WorkspaceManifest manifest, bool discovered)
        {
            var units = await CompileAsync();
            SymbolIdentity.Scope = this;

            foreach (var unit in units) unit.Types = await Relationships.GetTypesAsync(unit.Project);

            int unresolvedNames = 0, unresolvedCalls = 0;

            foreach (var unit in units)
            {
                var (names, calls) = await CollectAsync(unit, units);
                unresolvedNames += names;
                unresolvedCalls += calls;
            }

            return Build(manifest, discovered, units, unresolvedNames, unresolvedCalls);
        }

        private async Task<List<Unit>> CompileAsync()
        {
            var units = new List<Unit>();
            var byRoslynId = new Dictionary<ProjectId, Unit>();

            // Dependencies come first, so their units exist when needed.
            for (int i = 0; i < variants.Count; i++)
            {
                if (variants[i].RoslynId is not { } id) continue;

                var project = loader.Solution.GetProject(id)!;
                var compilation = await project.GetCompilationAsync()
                    ?? throw new InvalidOperationException($"Compilation unavailable: {variants[i].Path}");
                var unit = new Unit(i, variants[i], project, compilation);

                owners[compilation.Assembly] = unit.Variant.ProjectId;

                // Roslyn wraps a referenced project whose frameworks differ, so
                // each compilation's own view of it must be registered as well.
                foreach (var reference in compilation.References.OfType<CompilationReference>())
                {
                    if (owners.TryGetValue(reference.Compilation.Assembly, out var owner) &&
                        compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol view)
                        owners[view] = owner;
                }

                unit.Closure.Add(unit.Variant.ProjectId, unit);
                var pending = new Queue<Unit>([unit]);

                while (pending.TryDequeue(out var current))
                {
                    foreach (var reference in current.Project.ProjectReferences)
                    {
                        if (byRoslynId.TryGetValue(reference.ProjectId, out var target) &&
                            unit.Closure.TryAdd(target.Variant.ProjectId, target))
                            pending.Enqueue(target);
                    }
                }

                foreach (var error in compilation.GetDiagnostics()
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => (d.Id, Message: d.GetMessage(), Span: d.Location.GetLineSpan()))
                    .Select(d => $"{d.Id}: {d.Message} ({(d.Span.Path.Length == 0 ? "no location" : loader.Relative(d.Span.Path))}:{d.Span.StartLinePosition.Line + 1})"))
                {
                    unit.Errors++;
                    unit.Variant.Problems.Add(loader.Portable(error));
                }

                byRoslynId.Add(id, unit);
                units.Add(unit);
            }

            return units;
        }

        private async Task<(int Names, int Calls)> CollectAsync(Unit unit, List<Unit> units)
        {
            string File(string path) => path.Replace('\\', '/');

            // File paths are produced relative to the input's folder.
            string root = loader.Root;

            foreach (var item in await DeclarationIndex.CollectAsync(unit.Project, root))
            {
                declared.TryAdd(item.SymbolId, item);
                Add(locations, (item.SymbolId, File(item.File), item.StartLine, item.EndLine), unit.Index);
            }

            void Report(string kind, SemanticModel model, SyntaxNode node)
            {
                var info = model.GetSymbolInfo(node);
                var span = node.GetLocation().GetLineSpan();
                var candidates = info.CandidateSymbols.Select(SymbolIdentity.GetId)
                    .Distinct().Order(StringComparer.Ordinal).ToArray();
                // OverloadResolutionFailure also covers invalid arguments. Only
                // classify it as ambiguous with evidence from the compiler.
                bool ambiguous = info.CandidateReason == CandidateReason.Ambiguous ||
                    candidates.Length > 1 && model.GetDiagnostics(node.Span)
                        .Any(d => (d.Id is "CS0121" or "CS0104" or "CS0229" or "CS0433") &&
                            node.Span.Contains(d.Location.SourceSpan));
                string reason = model.GetOperation(node) is IDynamicInvocationOperation
                    ? "dynamic" : info.CandidateReason == CandidateReason.None
                    ? "no-static-binding" : info.CandidateReason.ToString();
                issues.Add(new Issue(kind, ambiguous ? "ambiguous" : "unresolved",
                    reason, node.ToString().ReplaceLineEndings(" "),
                    SymbolIdentity.GetId(ReferenceIndex.Context(model, node)), loader.Relative(span.Path),
                    span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1,
                    unit.Index, candidates));
            }

            var (names, unresolvedNames) = await ReferenceIndex.CollectAsync(unit.Project, root,
                includeContext: true, onUnresolved: (model, node) => Report("References", model, node));

            // Locals and parameters are fully covered by accesses.
            foreach (var item in names.Where(x => x.Kind is not (
                "Namespace" or "Local" or "Parameter" or "RangeVariable" or "Discard" or "Label")))
                Relate(new("References", item.ContextId, item.TargetSymbolId, item.Kind,
                    File(item.File), item.Line, item.Column, null));

            var cache = new Dictionary<(string, string), int?>();
            var (calls, unresolvedCalls) = await CallGraph.CollectAsync(
                unit.Project, root, invocation => GetDispatchSet(unit, units, invocation, cache),
                (model, node) => Report("Calls", model, node));

            foreach (var item in calls)
                Relate(new("Calls", item.CallerId, item.TargetId, item.Dispatch,
                    File(item.File), item.Line, item.Column, item.DispatchSet));

            foreach (var item in await VariableAccess.CollectAsync(unit.Project, root))
                Relate(new("Accesses", item.ContextId, item.SymbolId, item.Access,
                    File(item.File), item.Line, item.Column, null));

            foreach (var item in Relationships.Collect(unit.Types, root, preserveThrough: true))
                Relate(new(item.Kind, item.SourceId, item.TargetId, item.Through,
                    File(item.File), item.Line, item.Column, null));

            return (unresolvedNames, unresolvedCalls);

            void Relate(RelationKey key) => Add(relations, key, unit.Index);
        }

        private static void Add<TKey>(Dictionary<TKey, SortedSet<int>> map, TKey key, int variant)
            where TKey : notnull
        {
            if (!map.TryGetValue(key, out var found)) map.Add(key, found = []);
            found.Add(variant);
        }

        private int? GetDispatchSet(
            Unit unit, List<Unit> units, IInvocationOperation invocation, Dictionary<(string, string), int?> cache)
        {
            var target = invocation.TargetMethod;
            var receiver = invocation.Instance?.Type ?? target.ContainingType;
            string declaredId = SymbolIdentity.GetId(target);
            var key = (declaredId + target.ToDisplayString(), SymbolIdentity.GetId(receiver) + receiver.ToDisplayString());

            if (cache.TryGetValue(key, out var known)) return known;

            var found = new SortedDictionary<string, List<DispatchWitness>>(StringComparer.Ordinal);

            foreach (var other in units)
            {
                if (GetEvidence(unit, other, units) is not { } evidence) continue;

                foreach (var destination in FindDestinations(unit, other, target, receiver))
                {
                    string id = SymbolIdentity.GetId(destination);
                    if (id == declaredId) continue;
                    if (!found.TryGetValue(id, out var witnesses)) found.Add(id, witnesses = []);
                    witnesses.Add(new DispatchWitness(other.Index, evidence));
                }
            }

            int? result = null;

            if (found.Count > 0)
            {
                var candidates = found.Select(f => new Candidate(f.Key, f.Value.ToArray())).ToArray();
                string text = declaredId + JsonSerializer.Serialize(candidates);

                if (!setIndex.TryGetValue(text, out int index))
                {
                    setIndex.Add(text, index = sets.Count);
                    sets.Add((declaredId, candidates));
                }
                result = index;
            }

            cache.Add(key, result);
            return result;
        }

        // Null when the two could not run together, because they need different
        // variants of the same project.
        private static int[]? GetEvidence(Unit caller, Unit candidate, List<Unit> units)
        {
            static bool Has(Unit host, Unit unit) =>
                host.Closure.TryGetValue(unit.Variant.ProjectId, out var used) && used == unit;

            var hosts = units.Where(host => Has(host, caller) && Has(host, candidate))
                .Select(host => host.Index).ToArray();
            if (hosts.Length > 0) return hosts;

            return caller.Closure.All(pair =>
                !candidate.Closure.TryGetValue(pair.Key, out var other) || other == pair.Value)
                ? []
                : null;
        }

        // Symbols belong to one compilation, so the call is first translated
        // into the candidate's own view of the same members.
        private static IMethodSymbol[] FindDestinations(
            Unit caller, Unit candidate, IMethodSymbol target, ITypeSymbol receiver)
        {
            var compilation = candidate.Compilation;

            if (caller == candidate)
                return Relationships.FindDestinations(compilation, candidate.Types, target, receiver);

            var definition = Translate(target.OriginalDefinition, compilation);
            if (definition == null) return [];

            var exactTarget = Translate(target, compilation);
            var exactReceiver = Translate(receiver, compilation);

            if (exactTarget != null && exactReceiver != null)
                return Relationships.FindDestinations(compilation, candidate.Types, exactTarget, exactReceiver);

            // The caller's own type parameters mean nothing elsewhere. Any type
            // arguments are then possible.
            bool open = Relationships.HasTypeParameter(receiver) ||
                Relationships.HasTypeParameter(target.ContainingType);

            ITypeSymbol? view = receiver is ITypeParameterSymbol
                ? definition.ContainingType
                : Translate(receiver.OriginalDefinition, compilation);

            return view == null
                ? []
                : Relationships.FindDestinations(
                    compilation, candidate.Types, definition, view, unknownArguments: !open);
        }

        private static T? Translate<T>(T symbol, Compilation compilation) where T : class, ISymbol
        {
            string id = SymbolIdentity.GetId(symbol);

            // The identity check rejects same-named assemblies.
            return SymbolFinder.FindSimilarSymbols(symbol, compilation)
                .FirstOrDefault(x => SymbolIdentity.GetId(x) == id);
        }

        private SemanticWorkspace Build(
            WorkspaceManifest manifest, bool discovered, List<Unit> units, int unresolvedNames, int unresolvedCalls)
        {
            // Containers of anything reported are reported too.
            var needed = new HashSet<string>(declared.Keys, StringComparer.Ordinal);
            foreach (var key in relations.Keys) { needed.Add(key.Source); needed.Add(key.Target); }
            foreach (var set in sets) needed.UnionWith(set.Candidates.Select(c => c.Target));
            foreach (var item in declared.Values) needed.Add(item.ContainingSymbolId);
            foreach (var issue in issues)
            {
                needed.Add(issue.Source);
                needed.UnionWith(issue.Candidates);
            }
            needed.Remove("");

            var projects = variants
                .Select(v => new SemanticProject(v.ProjectId, v.Path))
                .Distinct()
                .OrderBy(p => p.Path, StringComparer.Ordinal)
                .ToArray();

            // Loading order is an implementation detail.
            var variantOrder = Enumerable.Range(0, variants.Count)
                .OrderBy(i => variants[i].Path, StringComparer.Ordinal)
                .ThenBy(i => variants[i].Framework, StringComparer.Ordinal)
                .ThenBy(i => variants[i].Id, StringComparer.Ordinal)
                .ToArray();
            var variantPosition = Positions(variantOrder);
            int[] Variants(IEnumerable<int> found) => found.Select(i => variantPosition[i]).Order().ToArray();

            var files = locations
                .GroupBy(l => l.Key.Id)
                .ToDictionary(g => g.Key, g => g
                    .OrderBy(l => l.Key.File, StringComparer.Ordinal)
                    .ThenBy(l => l.Key.Start)
                    .ThenBy(l => l.Key.End)
                    .Select(l => new SemanticLocation(l.Key.File, l.Key.Start, l.Key.End, Variants(l.Value)))
                    .ToArray());

            var ids = needed
                .OrderBy(id => observed[id].Origin == "workspace" ? 0 : observed[id].Origin == "external" ? 1 : 2)
                .ThenBy(id => files.TryGetValue(id, out var found) ? found[0].File : "~", StringComparer.Ordinal)
                .ThenBy(id => files.TryGetValue(id, out var found) ? found[0].StartLine : 0)
                .ThenBy(id => observed[id].Signature, StringComparer.Ordinal)
                .ThenBy(id => id, StringComparer.Ordinal)
                .ToArray();
            var position = Positions(ids);

            var entities = ids.Select(id =>
            {
                var info = observed[id];
                var item = declared.GetValueOrDefault(id);

                return new SemanticEntity(
                    id, info.Origin, info.ProjectId, info.Assembly, info.ExternalIdentity, info.Kind, item?.MethodKind,
                    item?.Name ?? info.Name, item?.Signature ?? info.Signature,
                    item != null && position.TryGetValue(item.ContainingSymbolId, out int container) ? container : null,
                    files.GetValueOrDefault(id) ?? []);
            }).ToArray();

            var unitAt = units.ToDictionary(u => u.Index);
            BindingEvidence Evidence(int index, RelationKey key)
            {
                var target = observed[key.Target].ProjectId;
                int? bound = target != null && unitAt[index].Closure.TryGetValue(target, out var dependency)
                    ? variantPosition[dependency.Index] : null;
                return new BindingEvidence(variantPosition[index], bound, key.Kind switch
                {
                    "Calls" or "Accesses" => "operation",
                    "Overrides" => "overridden-member",
                    "Implements" => "interface-map",
                    _ => "symbol-info"
                });
            }

            var setOrder = Enumerable.Range(0, sets.Count)
                .OrderBy(i => position[sets[i].Declared])
                .ThenBy(i => JsonSerializer.Serialize(sets[i].Candidates), StringComparer.Ordinal)
                .ToArray();
            var setPosition = Positions(setOrder);

            var links = relations
                .Where(r => r.Key.Source.Length > 0 && r.Key.Target.Length > 0)
                .Select(r => new SemanticRelation(
                    r.Key.Kind, position[r.Key.Source], position[r.Key.Target], r.Key.Detail,
                    r.Key.File, r.Key.Line, r.Key.Column, Variants(r.Value),
                    r.Key.DispatchSet is { } set ? setPosition[set] : null,
                    r.Value.Select(v => Evidence(v, r.Key)).OrderBy(e => e.Variant).ToArray()))
                .OrderBy(r => r.File, StringComparer.Ordinal)
                .ThenBy(r => r.Line)
                .ThenBy(r => r.Column)
                .ThenBy(r => r.Kind, StringComparer.Ordinal)
                .ThenBy(r => r.Source)
                .ThenBy(r => r.Target)
                .ThenBy(r => r.Detail, StringComparer.Ordinal)
                .ThenBy(r => r.DispatchSet)
                .ToArray();

            var details = variantOrder.Select(i =>
            {
                var variant = variants[i];
                var unit = unitAt.GetValueOrDefault(i);

                return new SemanticVariant(
                    variant.Id, variant.ProjectId, variant.Framework, unit?.Compilation.Assembly.Identity.ToString(),
                    variant.Selected ? "selected" : "transitive",
                    unit == null ? "not-loaded" : variant.Problems.Count > 0 ? "incomplete" : "analyzed",
                    unit == null ? [] : Variants(unit.Project.ProjectReferences
                        .Select(r => units.First(u => u.Project.Id == r.ProjectId).Index).Distinct()),
                    unit?.Project.Documents.Count() ?? 0,
                    unit?.Errors ?? 0,
                    variant.Problems.ToArray(),
                    variant.Messages.ToArray());
            }).ToArray();

            bool complete = discovered && details.All(v => v.Status == "analyzed");
            int crossProject = links.Count(r =>
                entities[r.Source].ProjectId is { } from && entities[r.Target].ProjectId is { } to && from != to);

            return new SemanticWorkspace(
                1, "roslyn", manifest.Input, manifest.Configuration, manifest.Platform,
                complete ? "complete" : "incomplete",
                new SemanticSummary(
                    entities.Count(e => e.Origin == "workspace"),
                    entities.Count(e => e.Origin == "external"),
                    links.Length,
                    crossProject,
                    links.Count(r => entities[r.Target].Origin == "external"),
                    unresolvedNames,
                    unresolvedCalls, issues.Count(i => i.Status == "ambiguous")),
                projects,
                details,
                external.Select(a => new ExternalAssembly(a.Key, a.Value.ToArray())).ToArray(),
                entities,
                links,
                setOrder.Select(i => new DispatchSet(
                    position[sets[i].Declared],
                    sets[i].Candidates
                        .Select(c => new DispatchCandidate(position[c.Target],
                            c.Witnesses.Any(w => w.HostVariants.Length > 0) ? "shared-host" : "no-shared-host",
                            c.Witnesses.Select(w => new DispatchWitness(
                                variantPosition[w.ImplementationVariant], Variants(w.HostVariants)))
                                .OrderBy(w => w.ImplementationVariant).ToArray()))
                        .OrderBy(c => c.Target)
                        .ToArray())).ToArray(),
                issues.Select(i => new BindingIssue(i.Kind, i.Status, i.Reason, i.Text,
                    i.Source.Length == 0 ? null : position[i.Source], i.File, i.Line, i.Column,
                    variantPosition[i.Variant], i.Candidates.Select(c => position[c]).Order().ToArray()))
                    .OrderBy(i => i.File, StringComparer.Ordinal).ThenBy(i => i.Line).ThenBy(i => i.Column)
                    .ThenBy(i => i.Kind, StringComparer.Ordinal).ThenBy(i => i.Variant)
                    .ThenBy(i => i.Text, StringComparer.Ordinal).ToArray(),
                manifest.WorkspaceDiagnostics);
        }

        private static Dictionary<T, int> Positions<T>(T[] items) where T : notnull =>
            items.Select((item, index) => (item, index)).ToDictionary(x => x.item, x => x.index);
    }
}
