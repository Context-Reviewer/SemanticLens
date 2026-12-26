namespace SemanticLens.Core;

// Technology-independent results. Nothing here may depend on Roslyn or MSBuild,
// so other providers can produce the same model.
//
// Entity, relation and variant lists refer to each other by position.

public sealed record SemanticWorkspace(
    int SchemaVersion,
    string Provider,
    string Input,
    string Configuration,
    string Platform,
    string Status,
    SemanticSummary Summary,
    SemanticProject[] Projects,
    SemanticVariant[] Variants,
    ExternalAssembly[] ExternalAssemblies,
    SemanticEntity[] Entities,
    SemanticRelation[] Relations,
    DispatchSet[] DispatchSets,
    BindingIssue[] BindingIssues,
    string[] Diagnostics,
    Contribution[]? Contributions = null,
    bool RequiresManifest = false);

public sealed record SemanticSummary(
    int WorkspaceEntities,
    int ExternalEntities,
    int Relations,
    int CrossProjectRelations,
    int ExternalRelations,
    int UnresolvedNames,
    int UnresolvedCalls,
    int AmbiguousBindings);

public sealed record SemanticProject(string Id, string Path, string Kind = "project", string? Version = null,
    string? ContributionId = null, string? Key = null);

// A variant is an analysis context. Framework and build properties are optional.
public sealed record SemanticVariant(
    string Id,
    string? ProjectId,
    string? TargetFramework,
    string? AssemblyIdentity,
    string Reason,
    string Status,
    int[] References,
    int Documents,
    int Errors,
    string[] Problems,
    string[] Messages,
    string? Configuration = null,
    string? Platform = null,
    string? ContributionId = null, string? Key = null);

public sealed record ExternalAssembly(string Name, string[] Versions);

// Origin is "workspace", "external" or "shared". Shared entities, such as
// namespaces, belong to no single project or assembly.
public sealed record SemanticEntity(
    string Id,
    string Origin,
    string? ProjectId,
    string? Assembly,
    string? ExternalIdentity,
    string Kind,
    string? Detail,
    string Name,
    string Signature,
    int? Container,
    SemanticLocation[] Declarations,
    string? Key = null,
    string? ContributionId = null,
    string? CorrelationHint = null);

public sealed record SemanticLocation(
    string? File,
    int? StartLine,
    int? EndLine,
    int[] Variants,
    string Kind = "source",
    string? Locator = null,
    string? Origin = null);

// Variants lists where the relation was found. A call made only under one
// configuration or framework is not claimed for the others.
public sealed record SemanticRelation(
    string Kind,
    int Source,
    int Target,
    string Detail,
    string? File,
    int? Line,
    int? Column,
    int[] Variants,
    int? DispatchSet,
    BindingEvidence[] Evidence,
    string? Key = null);

// A confirmed static binding describes the compiler's selection, never execution.
public sealed record BindingEvidence(
    int Variant, int? TargetVariant, string Basis, string Status,
    string? Id = null, string? ContributionId = null,
    string? RecordingId = null, SemanticLocation? Location = null);

public sealed record BindingIssue(
    string Kind, string Status, string Reason, string Text, int? Source,
    string? File, int? Line, int? Column, int Variant, int[] Candidates,
    string? Id = null, SemanticLocation? Location = null);

// Destinations that static types allow for a virtual call. These are not
// observed calls.
public sealed record DispatchSet(int DeclaredTarget, DispatchCandidate[] Candidates);

// Evidence describes the provider's reason for inferring a possible destination.
public sealed record DispatchCandidate(int Target, string Evidence, DispatchWitness[] Witnesses, string? Id = null)
{
    public string Status => "inferred";
}

public sealed record DispatchWitness(int ImplementationVariant, int[] HostVariants);
