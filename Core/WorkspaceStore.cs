using System.Text.Json;

namespace SemanticLens.Core;

public static class WorkspaceStore
{
    public const int Version = 2;

    // Schema 1 is read in place. Never mint provenance for old, unversioned observations.
    public static SemanticWorkspace Read(JsonElement json)
    {
        if (json.GetProperty("SchemaVersion").GetInt32() is not (1 or Version))
            throw new InvalidDataException("Unsupported semantic schema.");
        var model = json.Deserialize<SemanticWorkspace>() ?? throw new InvalidDataException("Empty report.");
        Validate(model);
        return model;
    }

    public static SemanticWorkspace Load(string path)
    {
        using var json = JsonDocument.Parse(File.ReadAllBytes(path));
        return Read(json.RootElement);
    }

    public static void Save(string path, SemanticWorkspace model)
    {
        if (model.SchemaVersion != Version) throw new InvalidDataException("Legacy reports are read-only.");
        Validate(model);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(stream, model);
    }

    internal static void Validate(SemanticWorkspace w)
    {
        static void Require(bool valid, string name)
        {
            if (!valid) throw new InvalidDataException("Invalid workspace " + name);
        }
        static HashSet<string> Unique(IEnumerable<string?> values, string name)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in values) Require(!string.IsNullOrWhiteSpace(id) && ids.Add(id), name);
            return ids;
        }
        bool legacy = w.SchemaVersion == 1;
        var providers = w.Contributions ?? [];
        Require(legacy || providers.Length > 0, "provenance");
        var scopes = Unique(providers.Select(c => c.Id), "contribution");
        foreach (var c in providers)
        {
            Require(c.Id == Identity.Scope(c.Provider, c.Artifact), "contribution identity");
            Require(c.Status is "complete" or "incomplete" or "unsupported", "result status");
            Require(!new[] { c.Provider.Id, c.Provider.Version, c.Artifact.Kind, c.Artifact.Id, c.Artifact.Version }
                .Any(string.IsNullOrWhiteSpace), "provider or artifact identity");
        }
        Require(w.Status is "complete" or "incomplete" or "unsupported", "status");
        Require(w.Status != "complete" || providers.All(p => p.Status == "complete") &&
            w.Variants.All(v => v.Status == "analyzed"), "completion claim");
        var projects = Unique(w.Projects.Select(p => p.Id), "unit");
        Unique(w.Variants.Select(v => v.Id), "variant");
        Unique(w.Entities.Select(e => legacy ? e.Id : e.Key), "entity");
        if (!legacy)
        {
            Unique(w.Relations.Select(r => r.Key), "relationship");
            Unique(w.Projects.Select(p => p.Key), "unit key");
            Unique(w.Variants.Select(v => v.Key), "variant key");
            foreach (var p in w.Projects) Require(scopes.Contains(p.ContributionId!), "unit origin");
        }

        void Variant(int i) => Require((uint)i < (uint)w.Variants.Length, "variant link");
        void Entity(int i) => Require((uint)i < (uint)w.Entities.Length, "entity link");
        void Location(SemanticLocation l)
        {
            foreach (int i in l.Variants) Variant(i);
            Require(l.Kind == "source" ? !string.IsNullOrEmpty(l.File) && l.StartLine > 0 && l.EndLine >= l.StartLine :
                !string.IsNullOrEmpty(l.Kind) && !string.IsNullOrEmpty(l.Locator) && !string.IsNullOrEmpty(l.Origin),
                "location");
        }
        foreach (var v in w.Variants)
        {
            Require(v.ProjectId == null || projects.Contains(v.ProjectId), "variant unit");
            Require(legacy || scopes.Contains(v.ContributionId!), "variant origin");
            foreach (var i in v.References) Variant(i);
        }
        foreach (var e in w.Entities)
        {
            Require(!string.IsNullOrWhiteSpace(e.Id), "local identity");
            Require(e.ProjectId == null || projects.Contains(e.ProjectId), "entity unit");
            Require(legacy || scopes.Contains(e.ContributionId!) && e.Key == Identity.Key(e.ContributionId, "entity", e.Id),
                "entity identity");
            if (e.Container is int parent) Entity(parent);
            foreach (var l in e.Declarations) Location(l);
        }
        foreach (var r in w.Relations)
        {
            Entity(r.Source);
            Entity(r.Target);
            if (r.DispatchSet is int set) Require((uint)set < (uint)w.DispatchSets.Length &&
                w.DispatchSets[set].DeclaredTarget == r.Target, "dispatch link");
            Require(r.Evidence.Length > 0 && r.Variants.SequenceEqual(r.Evidence.Select(p => p.Variant).Distinct().Order()),
                "evidence variants");
            foreach (var p in r.Evidence)
            {
                Variant(p.Variant);
                if (p.TargetVariant is int target) Variant(target);
                Require(legacy || p.ContributionId == w.Variants[p.Variant].ContributionId, "evidence origin");
                Require(p.Status is "confirmed" or "metadata" or "reconstructed" or "inferred" or "framework" or "observed",
                    "evidence class");
                Require(!string.IsNullOrWhiteSpace(p.Basis), "evidence basis");
                Require((p.Status == "observed") == !string.IsNullOrWhiteSpace(p.RecordingId), "recording");
                if (p.Location != null) Location(p.Location);
            }
        }
        foreach (var b in w.BindingIssues)
        {
            Variant(b.Variant);
            Require(b.Status is "ambiguous" or "unresolved", "finding");
            if (b.Source is int source) Entity(source);
            foreach (var i in b.Candidates) Entity(i);
            if (b.Location != null) Location(b.Location);
        }
        foreach (var set in w.DispatchSets)
        {
            Entity(set.DeclaredTarget);
            foreach (var item in set.Candidates)
            {
                Entity(item.Target);
                foreach (var witness in item.Witnesses)
                {
                    Variant(witness.ImplementationVariant);
                    foreach (var i in witness.HostVariants) Variant(i);
                }
            }
        }
        if (!legacy) Unique(w.Relations.SelectMany(r => r.Evidence).Select(p => p.Id)
            .Concat(w.BindingIssues.Select(b => b.Id))
            .Concat(w.DispatchSets.SelectMany(s => s.Candidates).Select(c => c.Id)), "evidence identity");
    }
}
