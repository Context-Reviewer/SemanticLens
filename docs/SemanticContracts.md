# Semantic workspace contracts (Phase 4D)

## Audit of the accepted 4C baseline

The starting commit was [60db46d](https://github.com/Context-Reviewer/SemanticLens/commit/60db46dd926eb95e30a653b3994dc4d4a94bc948). The existing workspace records already used primitive values, deterministic array positions and source variants. Keep that representation for interchange. Keep the classic single-project indexes and browser separate.

| Boundary at 4C | Decision in 4D |
| --- | --- |
| MSBuild discovery, project loading and framework resolution | Stay in the analyzer. Only C# reports need the discovery manifest. |
| Symbol identity, declarations, calls, references, accesses, overrides and interface maps | Roslyn remains authoritative. Preserve its original local IDs, compiler-selected variants, dispatch witnesses and site ordering. |
| Roslyn session built the complete report and summary | Emit one local graph. The shared builder owns composition, scopes, evidence links, summary and completion status. |
| One provider string, source-only locations, confirmed-only binding evidence | Add versioned contributions, typed locations and per-record evidence classes. Keep unresolved findings separate from selected targets. |
| Launcher and browser assumed a solution manifest, source sites and confirmed static links | Allow standalone reports. Render metadata and provenance directly. Restrict the static calls graph to links with confirmed evidence in the selected context. |

## Provider boundary

[SemanticLens.Core](../Core/SemanticLens.Core.csproj) targets .NET 10 with no package references, WPF, Roslyn or MSBuild dependencies. [Providers.cs](../Core/Providers.cs) defines the in-process contract. A provider advertises a stable ID, version, supported input kinds and capabilities. It receives an analysis request, optional progress sink and cancellation token. It returns a versioned artifact and ordered local records in an emission. An unsupported request can return an empty emission with diagnostics. Cancellation aborts the request. Fatal failures propagate to the caller.

Use one result per provider and input version. Arrays must be deterministic within each emission. The builder sorts contributions by scope and remaps zero-based references, including containers, variant references, declaration locations, issues, dispatch sets and witnesses. Duplicate scopes, dangling positions, missing evidence and duplicate evidence IDs are rejected. Use one logical relationship with an evidence array for independent findings. A second provider can submit a supplement naming the exact scoped relationship key. The builder rejects orphan supplements.

`complete` requires all contributions complete and all variants analyzed. Mixed successes, partial results and skipped capabilities produce `incomplete`. Entirely unsupported requests produce `unsupported`. A valid analysis can still have unresolved names. Inspect findings, capability limitations, provider diagnostics and variant problems. Progress and cancellation are cooperative at stage and variant boundaries. Individual MSBuild operations may finish before cancellation is observed. Desktop cancellation also stops the worker process.

## Identity and provenance

- An input artifact has an ID, version, kind, display name and optional language and runtime. The contribution scope hashes an ordered JSON array containing the provider ID and version, artifact kind, ID, version, language and runtime. The hash is an identity token, not an authenticity check.
- C# uses the input filename, Roslyn assembly version and a snapshot fingerprint over the input bytes, discovery projection and captured document texts. This identifies the selected analysis inputs. It is not a content inventory of every installed SDK, generator or dependency. Changes to the snapshot can change scoped keys even for unchanged members.
- The compatibility collection `Projects` holds units. Its `Kind` can identify a project, package, assembly or module. A variant identifies an analysis context and can include configuration, platform, target framework and assembly identity. A provider without a build system can emit a single context with those fields absent.
- `Id` on entities is provider-local. `Key` is scoped to the exact contribution and local identity. Unit and variant keys stay stable when other contributions are added. Single-provider unit and variant IDs retain their original values for discovery joins. Multiple providers get scoped unit and variant IDs in the combined graph. Source IDs remain available for comparisons within the C# identity scheme.
- `CorrelationHint` suggests possible equivalence only. No automatic merge uses names, display signatures or hints. Resolve cross-version equivalence explicitly in future work.
- A relation key includes its contribution, scoped endpoints, meaning, detail and provider discriminator or site. Evidence IDs include the contribution and relationship key plus the provider-local evidence discriminator or serialized observation. Findings and dispatch candidates also have independent IDs. Fallback identities based on ordered positions are local to a reproducible snapshot. Never store bare array positions as cross-report identifiers.

## Locations and evidence

`Declarations` can be empty. A location can represent original `source` with a file and one-based line range, or a non-source `Kind` with a provider-defined `Locator` and explicit `Origin`. Examples include `metadata`, `binary-relative`, `instruction-offset` and `reconstructed`. Keep address bases, tokens and offsets in the locator. The browser never treats a reconstructed listing as an original document. Evidence and unresolved findings may have their own location. An entity can have several locations or none.

A relationship describes what connects its endpoints. Its evidence explains why. The same relationship may have several of these classes.

| Status | Interpretation |
| --- | --- |
| confirmed | Static binding selected by an authoritative analyzer |
| metadata | Derived from a metadata record |
| reconstructed | Derived from a recovered representation |
| inferred | A possible relationship, including separate dispatch alternatives |
| framework | Derived from a framework rule |
| observed | Event from the specified recording only. A recording ID is required. |

Unresolved and ambiguous findings carry a reason, context and optional candidates. They establish no selected target. The model assigns no numeric confidence. A supplementary observation does not promote a reconstructed or inferred relationship into a confirmed call.

## Reading and querying

`semantics.json` schema 2 extends the schema 1 graph with contributions, keys, richer evidence, typed locations and an explicit manifest requirement. The current reader accepts both versions. Schema 1 stays read-only. Rendering embeds its original JSON and uses its existing provider, IDs, evidence and source interpretation. The reader never fabricates provider versions or recording identities. Future schema numbers fail explicitly.

C# imports still validate the matching schema 3 `workspace.json`. Standalone schema 2 imports require only `semantics.json`. Existing HTML reports remain self-contained. A JSON-only import lacks source snapshots. Use trusted inputs and reports.

```csharp
var workspace = WorkspaceStore.Load(path);
IWorkspaceQuery query = new WorkspaceQuery(workspace);
foreach (var e in query.Entities(externalOnly: true))
foreach (var link in query.Incoming(e.Key ?? e.Id, new(RelationshipKind: "Calls")))
foreach (var proof in query.Evidence(link.Key))
    Console.WriteLine($"{link.SourceKey} {proof.Status} {proof.Basis}");
```

The [query interface](../Core/Queries.cs) supports entity lookup, unit and variant selection, declarations, bidirectional links, evidence, dispatch candidates, findings, diagnostics and completion status. Relationship variant filters apply to supporting evidence. Endpoint project filters select links touching either endpoint. The page uses its own in-memory projections of the same serialized graph.

## Validation and Phase 5 handoff

Run `pwsh -File Analyzer/Test-ProviderContracts.ps1` to exercise the [test-only provider](../tests/ProviderContracts/FixtureProvider.cs), a manifest-free workspace, legacy loading and browser behavior. The legacy JSON pair was generated by commit 60db46d from a small net10.0 project with a single call. The synthetic recording and recovered locations are fixture data. No binary or runtime collector is installed.

The current implementation materializes graphs, source snapshots and serialized reports in memory. Incoming and outgoing queries scan relationships. Large reports incur additional storage for provenance. Phase 5 should index scoped keys, endpoint directions and variant membership, compare indexed results against these queries, retain original evidence and prove deterministic reopen and invalidation. Preserve the distinction between snapshot keys and cross-version equivalence. Dynamic plugin loading, automatic cross-artifact identity matching and runtime instrumentation remain out of scope.
