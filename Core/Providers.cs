using System.Security.Cryptography;
using System.Text.Json;

namespace SemanticLens.Core;

public sealed record ProviderDescriptor(string Id, string Version, string[] SupportedInputs, string[] Capabilities);
public sealed record InputArtifact(string Id, string Version, string Kind, string Name,
    string? Language = null, string? Runtime = null);
public sealed record ProviderDiagnostic(string Code, string Severity, string Message);
public sealed record Contribution(string Id, ProviderDescriptor Provider, InputArtifact Artifact,
    string Status, ProviderDiagnostic[] Diagnostics, string[] Limitations);
public sealed record AnalysisRequest(string Input, string Kind, string? Configuration = null,
    string? Platform = null, string? Target = null);
public sealed record AnalysisProgress(string Stage, string? Item = null);

public interface IAnalysisProvider
{
    ProviderDescriptor Descriptor { get; }
    Task<ProviderResult> AnalyzeAsync(AnalysisRequest request, IProgress<AnalysisProgress>? progress,
        CancellationToken cancellation);
}

// Positions within one emission are local to it. A supplement must explicitly name
// a scoped relation key; signatures and correlation hints never authorize a join.
public sealed record Supplement(string RelationKey, BindingEvidence Evidence);
public sealed record Emission(SemanticProject[] Projects, SemanticVariant[] Variants,
    SemanticEntity[] Entities, SemanticRelation[] Relations, BindingIssue[] BindingIssues,
    DispatchSet[] DispatchSets, ExternalAssembly[] ExternalAssemblies, string[] Diagnostics,
    Supplement[]? Supplements = null)
{
    public static Emission Empty => new([], [], [], [], [], [], [], []);
}

public sealed record ProviderResult(ProviderDescriptor Provider, InputArtifact Artifact,
    string Status, Emission Data, ProviderDiagnostic[] Diagnostics, string[] Limitations)
{
    public string Scope => Identity.Scope(Provider, Artifact);
}

public static class Identity
{
    public static string Scope(ProviderDescriptor provider, InputArtifact artifact) =>
        Key("contribution", provider.Id, provider.Version, artifact.Kind, artifact.Id, artifact.Version,
            artifact.Language, artifact.Runtime);

    // JSON array framing distinguishes nulls, empty strings and separators inside IDs.
    public static string Key(params string?[] parts) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parts)));
}
