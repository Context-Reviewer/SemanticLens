using System.Text.Json;

namespace SemanticLens.Core;

public static class WorkspaceBuilder
{
    public static SemanticWorkspace Build(AnalysisRequest request, IEnumerable<ProviderResult> results,
        bool requiresManifest = false, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var parts = results.OrderBy(p => p.Scope, StringComparer.Ordinal).ToArray();
        if (parts.Length == 0 || parts.Select(p => p.Scope).Distinct().Count() != parts.Length)
            throw new InvalidDataException("Expected distinct provider and input versions.");

        var projects = new List<SemanticProject>();
        var variants = new List<SemanticVariant>();
        var entities = new List<SemanticEntity>();
        var relations = new List<SemanticRelation>();
        var issues = new List<BindingIssue>();
        var sets = new List<DispatchSet>();
        var supplements = new List<Supplement>();
        var contributions = new List<Contribution>();

        foreach (var part in parts)
        {
            cancellation.ThrowIfCancellationRequested();
            var data = part.Data;
            string scope = part.Scope;
            contributions.Add(new(scope, part.Provider, part.Artifact, part.Status, part.Diagnostics, part.Limitations));
            int entityBase = entities.Count, variantBase = variants.Count, setBase = sets.Count;
            int Position(int index, int length, int offset) => (uint)index < (uint)length
                ? index + offset : throw new InvalidDataException("Out-of-range local reference.");
            int Entity(int i) => Position(i, data.Entities.Length, entityBase);
            int Variant(int i) => Position(i, data.Variants.Length, variantBase);
            int[] Variants(int[] indices) => indices.Select(Variant).ToArray();
            string UnitId(string id) => parts.Length == 1 ? id : Identity.Key(scope, "unit", id);
            string? Project(string? id) => id == null ? null : UnitId(id);
            SemanticLocation Location(SemanticLocation l) => l with { Variants = Variants(l.Variants) };

            projects.AddRange(data.Projects.Select(p => p with
            {
                Id = UnitId(p.Id), Key = Identity.Key(scope, "unit", p.Id), ContributionId = scope
            }));
            variants.AddRange(data.Variants.Select(v => v with
            {
                Key = Identity.Key(scope, "variant", v.Id),
                Id = parts.Length == 1 ? v.Id : Identity.Key(scope, "variant", v.Id),
                ProjectId = Project(v.ProjectId), References = Variants(v.References), ContributionId = scope
            }));
            entities.AddRange(data.Entities.Select(e => e with
            {
                Key = Identity.Key(scope, "entity", e.Id), ContributionId = scope,
                ProjectId = Project(e.ProjectId), Container = e.Container is int i ? Entity(i) : null,
                Declarations = e.Declarations.Select(Location).ToArray()
            }));
            sets.AddRange(data.DispatchSets.Select((s, index) => new DispatchSet(Entity(s.DeclaredTarget),
                s.Candidates.Select(c => c with
                {
                    Id = Identity.Key(scope, "dispatch", JsonSerializer.Serialize(index), entities[Entity(c.Target)].Key),
                    Target = Entity(c.Target),
                    Witnesses = c.Witnesses.Select(w => new DispatchWitness(Variant(w.ImplementationVariant),
                        Variants(w.HostVariants))).ToArray()
                }).ToArray())));
            issues.AddRange(data.BindingIssues.Select((b, index) => b with
            {
                Id = Identity.Key(scope, "finding", b.Id ?? JsonSerializer.Serialize(index)),
                Source = b.Source is int i ? Entity(i) : null, Variant = Variant(b.Variant),
                Candidates = b.Candidates.Select(Entity).ToArray(),
                Location = b.Location == null ? null : Location(b.Location)
            }));

            BindingEvidence Proof(string key, BindingEvidence proof)
            {
                int variant = Variant(proof.Variant);
                return proof with
                {
                    Id = Identity.Key(scope, "evidence", key, proof.Id ?? JsonSerializer.Serialize(proof)),
                    ContributionId = scope, Variant = variant,
                    TargetVariant = proof.TargetVariant is int t ? Variant(t) : null,
                    Location = proof.Location == null ? null : Location(proof.Location)
                };
            }

            foreach (var r in data.Relations)
            {
                cancellation.ThrowIfCancellationRequested();
                int source = Entity(r.Source), target = Entity(r.Target);
                string key = Identity.Key(scope, "relation", entities[source].Key, entities[target].Key,
                    r.Kind, r.Detail, r.Key ?? JsonSerializer.Serialize(new { r.File, r.Line, r.Column, r.DispatchSet }));
                relations.Add(r with
                {
                    Key = key, Source = source, Target = target, Variants = Variants(r.Variants),
                    DispatchSet = r.DispatchSet is int d ? Position(d, data.DispatchSets.Length, setBase) : null,
                    Evidence = r.Evidence.Select(p => Proof(key, p)).ToArray()
                });
            }
            foreach (var extra in data.Supplements ?? [])
                supplements.Add(new(extra.RelationKey, Proof(extra.RelationKey, extra.Evidence)));
        }

        if (supplements.Count > 0)
        {
            var positions = relations.Select((r, i) => (r.Key, i)).ToDictionary(x => x.Key!, x => x.i);
            foreach (var group in supplements.GroupBy(s => s.RelationKey))
            {
                if (!positions.TryGetValue(group.Key, out var i))
                    throw new InvalidDataException("Evidence names an unknown relationship.");
                var r = relations[i];
                var proofs = r.Evidence.Concat(group.Select(s => s.Evidence)).ToArray();
                relations[i] = r with { Evidence = proofs, Variants = proofs.Select(p => p.Variant).Distinct().Order().ToArray() };
            }
        }

        int cross = relations.Count(r => entities[r.Source].ProjectId is { } from &&
            entities[r.Target].ProjectId is { } to && from != to);
        var summary = new SemanticSummary(entities.Count(e => e.Origin == "workspace"),
            entities.Count(e => e.Origin == "external"), relations.Count, cross,
            relations.Count(r => entities[r.Target].Origin == "external"),
            issues.Count(i => i.Kind == "References"), issues.Count(i => i.Kind == "Calls"),
            issues.Count(i => i.Status == "ambiguous"));
        string status = parts.All(p => p.Status == "unsupported") ? "unsupported" :
            parts.All(p => p.Status == "complete") && variants.All(v => v.Status == "analyzed") ? "complete" : "incomplete";
        var workspace = new SemanticWorkspace(WorkspaceStore.Version, parts.Length == 1 ? parts[0].Provider.Id : "multiple",
            Path.GetFileName(request.Input), request.Configuration ?? "", request.Platform ?? "", status, summary,
            projects.ToArray(), variants.ToArray(), parts.SelectMany(p => p.Data.ExternalAssemblies).ToArray(),
            entities.ToArray(), relations.ToArray(), sets.ToArray(), issues.ToArray(),
            parts.SelectMany(p => p.Data.Diagnostics).ToArray(), contributions.ToArray(), requiresManifest);
        WorkspaceStore.Validate(workspace);
        return workspace;
    }
}
