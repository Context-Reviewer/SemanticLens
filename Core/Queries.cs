namespace SemanticLens.Core;

public sealed record QueryFilter(string? ProjectId = null, string? VariantId = null,
    string? RelationshipKind = null, string? EvidenceStatus = null);
public sealed record Link(string Key, string Kind, string SourceKey, string TargetKey, string Detail);

public interface IWorkspaceQuery
{
    string Status { get; }
    IReadOnlyList<Contribution> Contributions { get; }
    IReadOnlyList<SemanticProject> Units { get; }
    IReadOnlyList<SemanticVariant> Variants { get; }
    IEnumerable<(string TargetKey, DispatchCandidate Candidate)> Candidates(string relationKey);
    SemanticEntity? Find(string key);
    IEnumerable<SemanticEntity> Entities(QueryFilter? filter = null, bool externalOnly = false);
    IEnumerable<SemanticLocation> Declarations(string key, string? variantId = null);
    IEnumerable<Link> Incoming(string key, QueryFilter? filter = null);
    IEnumerable<Link> Outgoing(string key, QueryFilter? filter = null);
    IEnumerable<BindingEvidence> Evidence(string relationKey, string? variantId = null);
    IEnumerable<BindingIssue> Findings(string? variantId = null);
    IEnumerable<ProviderDiagnostic> Diagnostics();
}

// Arrays belong to the report. Query callers address entities and links by key.
public sealed class WorkspaceQuery : IWorkspaceQuery
{
    readonly SemanticWorkspace w;
    readonly Dictionary<string, int> entities;
    readonly Dictionary<string, int> links;
    public string Status => w.Status;
    public IReadOnlyList<Contribution> Contributions => w.Contributions ?? [];
    public IReadOnlyList<SemanticProject> Units => w.Projects;
    public IReadOnlyList<SemanticVariant> Variants => w.Variants;
    public IEnumerable<(string TargetKey, DispatchCandidate Candidate)> Candidates(string relationKey)
    {
        if (links.TryGetValue(relationKey, out int index) && w.Relations[index].DispatchSet is int set)
            foreach (var item in w.DispatchSets[set].Candidates)
                yield return (EntityKey(item.Target), item);
    }
    string EntityKey(int i) => w.Entities[i].Key ?? w.Entities[i].Id;
    string LinkKey(int i) => w.Relations[i].Key ?? $"legacy/{i}";

    public WorkspaceQuery(SemanticWorkspace workspace)
    {
        w = workspace;
        entities = Enumerable.Range(0, w.Entities.Length).ToDictionary(EntityKey);
        links = Enumerable.Range(0, w.Relations.Length).ToDictionary(LinkKey);
    }

    public SemanticEntity? Find(string key) => entities.TryGetValue(key, out var i) ? w.Entities[i] : null;
    public IEnumerable<SemanticLocation> Declarations(string key, string? variantId = null) =>
        (Find(key)?.Declarations ?? []).Where(l => variantId == null || l.Variants.Any(i => w.Variants[i].Id == variantId));

    public IEnumerable<SemanticEntity> Entities(QueryFilter? filter = null, bool externalOnly = false)
    {
        var used = new HashSet<int>();
        if (filter?.VariantId is string variant)
        {
            foreach (var b in Findings(variant))
            {
                if (b.Source is int source) used.Add(source);
                used.UnionWith(b.Candidates);
            }
            foreach (var r in w.Relations)
            foreach (var proof in r.Evidence)
            {
                if (w.Variants[proof.Variant].Id == variant) used.Add(r.Source);
                if (w.Variants[proof.TargetVariant ?? proof.Variant].Id == variant) used.Add(r.Target);
            }
        }
        return w.Entities.Where((e, i) => (!externalOnly || e.Origin == "external") &&
            (filter?.ProjectId == null || e.ProjectId == filter.ProjectId) &&
            (filter?.VariantId == null || used.Contains(i) || Declarations(EntityKey(i), filter.VariantId).Any()));
    }

    public IEnumerable<Link> Incoming(string key, QueryFilter? filter = null) => Related(key, true, filter);
    public IEnumerable<Link> Outgoing(string key, QueryFilter? filter = null) => Related(key, false, filter);

    IEnumerable<Link> Related(string key, bool incoming, QueryFilter? filter)
    {
        if (!entities.TryGetValue(key, out int id)) yield break;
        for (int i = 0; i < w.Relations.Length; i++)
        {
            var r = w.Relations[i];
            if ((incoming ? r.Target : r.Source) != id ||
                filter?.RelationshipKind is string kind && r.Kind != kind ||
                filter?.ProjectId is string project && w.Entities[r.Source].ProjectId != project &&
                    w.Entities[r.Target].ProjectId != project ||
                !Evidence(LinkKey(i), filter?.VariantId).Any(p => filter?.EvidenceStatus == null || p.Status == filter.EvidenceStatus))
                continue;
            yield return new Link(LinkKey(i), r.Kind, EntityKey(r.Source), EntityKey(r.Target), r.Detail);
        }
    }

    public IEnumerable<BindingEvidence> Evidence(string relationKey, string? variantId = null) =>
        links.TryGetValue(relationKey, out var i)
            ? w.Relations[i].Evidence.Where(p => variantId == null || w.Variants[p.Variant].Id == variantId) : [];
    public IEnumerable<BindingIssue> Findings(string? variantId = null) =>
        w.BindingIssues.Where(b => variantId == null || w.Variants[b.Variant].Id == variantId);
    public IEnumerable<ProviderDiagnostic> Diagnostics() =>
        (w.Contributions ?? []).SelectMany(c => c.Diagnostics)
            .Concat(w.Diagnostics.Select(d => new ProviderDiagnostic("workspace", "diagnostic", d)))
            .Concat(w.Variants.SelectMany(v => v.Problems.Select(p => new ProviderDiagnostic(v.Id, "error", p))
                .Concat(v.Messages.Select(m => new ProviderDiagnostic(v.Id, "message", m)))));
}
