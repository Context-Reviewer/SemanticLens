// Technology-independent results. Nothing here may depend on Roslyn or MSBuild,
// so other providers can produce the same model.
//
// Entity, relation and variant lists refer to each other by position.

internal sealed record SemanticWorkspace(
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
    string[] Diagnostics);

internal sealed record SemanticSummary(
    int WorkspaceEntities,
    int ExternalEntities,
    int Relations,
    int CrossProjectRelations,
    int ExternalRelations,
    int UnresolvedNames,
    int UnresolvedCalls,
    int AmbiguousBindings);

internal sealed record SemanticProject(string Id, string Path);

// Problems make results incomplete. Messages come from the build, such as an
// offline package audit, and do not.
//
// Reason is "selected", or "transitive" for a framework that only an indirect
// reference needs.
internal sealed record SemanticVariant(
    string Id,
    string ProjectId,
    string TargetFramework,
    string? AssemblyIdentity,
    string Reason,
    string Status,
    int[] References,
    int Documents,
    int Errors,
    string[] Problems,
    string[] Messages);

internal sealed record ExternalAssembly(string Name, string[] Versions);

// Origin is "workspace", "external" or "shared". Shared entities, such as
// namespaces, belong to no single project or assembly.
internal sealed record SemanticEntity(
    string Id,
    string Origin,
    string? ProjectId,
    string Assembly,
    string? ExternalIdentity,
    string Kind,
    string? Detail,
    string Name,
    string Signature,
    int? Container,
    SemanticLocation[] Declarations);

internal sealed record SemanticLocation(
    string File,
    int StartLine,
    int EndLine,
    int[] Variants);

// Variants lists where the relation was found. A call made only under one
// configuration or framework is not claimed for the others.
internal sealed record SemanticRelation(
    string Kind,
    int Source,
    int Target,
    string Detail,
    string File,
    int Line,
    int Column,
    int[] Variants,
    int? DispatchSet,
    BindingEvidence[] Evidence);

// A confirmed static binding describes the compiler's selection, never execution.
internal sealed record BindingEvidence(int Variant, int? TargetVariant, string Basis)
{
    public string Status => "confirmed";
}

internal sealed record BindingIssue(
    string Kind, string Status, string Reason, string Text, int? Source,
    string File, int Line, int Column, int Variant, int[] Candidates);

// Destinations that static types allow for a virtual call. These are not
// observed calls.
internal sealed record DispatchSet(int DeclaredTarget, DispatchCandidate[] Candidates);

// Evidence is "shared-host" when some project's references include both the
// caller's and the candidate's project, counting the project itself. It is
// "no-shared-host" when only dynamic loading could bring them together.
internal sealed record DispatchCandidate(int Target, string Evidence, DispatchWitness[] Witnesses)
{
    public string Status => "inferred";
}

internal sealed record DispatchWitness(int ImplementationVariant, int[] HostVariants);
