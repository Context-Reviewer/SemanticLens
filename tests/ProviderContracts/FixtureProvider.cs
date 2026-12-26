// Controlled records only. This provider never opens an application or observes a process.
internal sealed class FixtureProvider(string id, string? support = null) : IAnalysisProvider
{
    public ProviderDescriptor Descriptor { get; } = new(id, "1", ["fixture"], ["symbols", "relationships"]);

    public Task<ProviderResult> AnalyzeAsync(AnalysisRequest request, IProgress<AnalysisProgress>? progress,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        progress?.Report(new("Reading fixture", request.Input));
        var artifact = new InputArtifact("catalog", "v1", request.Kind, request.Input, "fixture-language", "fixture-runtime");
        if (!Descriptor.SupportedInputs.Contains(request.Kind))
            return Task.FromResult(new ProviderResult(Descriptor, artifact, "unsupported", Emission.Empty,
                [new("format", "warning", "Unknown input kind")], []));

        var metadata = new SemanticLocation(null, null, null, [0], "metadata", "table:7", "catalog");
        var address = new SemanticLocation(null, null, null, [0], "binary-relative", "image+0x140", "image");
        var offset = new SemanticLocation(null, null, null, [0], "instruction-offset", "entry+4", "listing");
        var recovered = new SemanticLocation(null, null, null, [0], "reconstructed", "listing:8", "fixture reconstruction");
        var module = new SemanticProject("unit", "Engine", "module", "1");
        var variant = new SemanticVariant("v", "unit", null, null, "fixture", "analyzed", [], 0, 0, [], []);
        // The second provider deliberately reuses the same IDs and display names.
        var entry = new SemanticEntity("start", "workspace", "unit", null, null, "routine", null,
            "Entry", "Entry()", null, [metadata, address, recovered], CorrelationHint: "same-name");
        var target = new SemanticEntity("target", "external", null, null, "vendor/1", "service", null,
            "Endpoint", "Endpoint()", null, []);
        var possible = new SemanticEntity("candidate", "workspace", "unit", null, null, "routine", null,
            "Candidate", "Candidate()", null, [offset]);

        var data = new Emission([module, new("package", "SDK", "package", "1")], [variant],
            [entry, target, possible],
            [new("Calls", 0, 1, "Recovered call", null, null, null, [0], 0,
                [new(0, null, "listing", "reconstructed", Location: recovered),
                 new(0, null, "table", "metadata", Location: metadata)]),
             new("Registers", 0, 2, "Convention", null, null, null, [0], null,
                [new(0, 0, "fixture rule", "framework")])],
            [new("References", "ambiguous", "Two candidates", "alias", 0, null, null, null, 0, [1,2], Location: offset),
             new("Calls", "unresolved", "Missing target", "unknown", 0, null, null, null, 0, [])],
            [new(1, [new(2, "signature only", [new(0, [])])])], [], []);
        if (support != null)
            data = data with { Supplements = [new(support, new(0, null, "recorded event", "observed", RecordingId: "sample-42"))] };
        return Task.FromResult(new ProviderResult(Descriptor, artifact, "incomplete", data,
            [new("missing", "warning", "Partial symbol table")], ["Only fixture entries available."]));
    }
}
