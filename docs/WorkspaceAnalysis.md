# Cross-project semantic analysis (Phase 4B)

Run from the SemanticLens repository with PowerShell 7 and the .NET 10 SDK. Use a trusted, restored C# project, .sln or .slnx file. MSBuild design-time targets can execute code and create intermediate files.

```powershell
dotnet build Analyzer/SemanticLens.Analyzer.csproj -c Release
dotnet restore path/to/App.sln
dotnet Analyzer/bin/Release/net10.0/SemanticLens.Analyzer.dll analyze-workspace path/to/App.sln new-output-folder Release AnyCPU
```

The positional configuration, platform and optional final framework match [discovery](WorkspaceDiscovery.md). Choose a new directory each time. The command writes the schema 3 discovery manifest `workspace.json` and the [schema 2 semantic report](SemanticContracts.md) in `semantics.json`. Phase 4B and 4C schema 1 reports remain readable. Phase 4C adds a [self-contained browser](USER-GUIDE.md) in `Workspace.html`.

| Exit | Meaning | Where to look |
| --- | --- | --- |
| 0 | Discovery succeeded and the selected variants loaded and compiled without reported problems | Inspect binding issues even on success. Dynamic calls can lack a static target in valid code. |
| 2 | Partial analysis | Check discovery selections and diagnostics, variant problems, compiler errors and binding issues. Other projects can still be usable. |
| 1 | Invalid arguments or fatal failure | Read standard error. A partial output directory may exist. |

## Following a call

```powershell
$w = Get-Content new-output-folder/semantics.json -Raw | ConvertFrom-Json
foreach ($r in $w.Relations | Where-Object Kind -eq Calls) {
    $from = $w.Entities[$r.Source]
    $to = $w.Entities[$r.Target]
    if ($to.ProjectId -and $from.ProjectId -and $from.ProjectId -ne $to.ProjectId) {
        [pscustomobject]@{
            Caller = $from.Signature
            Target = $to.Signature
            File = $r.File
            Line = $r.Line
            TargetVariants = ($r.Evidence | ForEach-Object { $w.Variants[$_.TargetVariant].Id }) -join ','
        }
    }
}
```

Positions in arrays are zero-based and local to one report. Source lines and columns start at one. Use scoped entity keys within a versioned snapshot and provider-local C# IDs for comparisons within the same identity scheme. Join variant IDs to the manifest for effective global properties. A dependency reached through an SDK transitive reference can require an additional framework. Its variant has reason `transitive`. If a project directly requires conflicting evaluations of the same dependency, analysis reports their IDs and skips that consumer.

## Evidence and identity

- The report names its provider. The shared records in `Core/SemanticModel.cs` contain no Roslyn or MSBuild objects. The loader and analysis session own the compilation-specific mappings.
- Project identity separates equal assembly names. Declarations of one project member share an entity across configurations and frameworks. Each location records the variants that actually contain it. File-local types include the relative file in their identity. Locals and anonymous functions use source positions, so edits can change their IDs.
- Each variant reports its compiled assembly identity. External entities retain the complete referenced identity including version and public key token. `ExternalAssemblies` summarizes versions by name. Namespaces are shared. Implicit constructors, synthesized members and generated symbols may have no indexed declaration.
- `Calls`, `References`, `Accesses`, `Implements` and `Overrides` record both endpoints, the source site and per-variant evidence. The basis identifies the compiler operation, symbol lookup, interface map or override. A confirmed binding describes static resolution only. The target variant identifies the selected workspace dependency when applicable. For inherited implementations the evidence can come from a third type that establishes the interface contract.
- A non-null `DispatchSet` points to **inferred** alternatives for a virtual method invocation. Each witness identifies the variant providing the candidate type and any analyzed host variants whose reference closure includes both sides. An empty host list means no shared host was found. Neither label establishes runtime reachability. Incompatible variants of a shared dependency are excluded when there is no common host.
- `BindingIssues` preserves unresolved and ambiguous names and invocations with the syntax, location, source context when available, variant, reason and candidate entity positions. An ambiguous invocation can also have a separate ambiguous identifier. Counts are per syntax category and variant. Candidate lists alone do not establish ambiguity. A single-member method group in `nameof` is a reference only.

## Scope and validation

Source generators can contribute to compilation, but their generated document bodies are outside the index. Implicit calls without explicit syntax, property and event dispatch, and runtime delegate targets are outside this pass. Generic dispatch is conservative when arguments are unknown. Build messages can depend on SDK, package state and machine paths. Compare reports using the same inputs and environment. Single-project reports are unchanged. The workspace browser reads this model and looks up evaluated build properties by variant ID in the discovery manifest.

Run `pwsh -File Analyzer/Test-WorkspaceAnalysis.ps1` for the controlled fixtures. CI runs them alongside the existing regression, completeness, browser and discovery suites. The real-solution checks below are separate to avoid fetching third-party source in CI.

| Upstream snapshot | Projects | Relations | Cross-project | Cross-project calls |
| --- | ---: | ---: | ---: | ---: |
| [GuardClauses](https://github.com/ardalis/GuardClauses/tree/41162c46946214600a1f5a55b0abc94b0744691a) | 2 | 13,736 | 2,868 | 571 |
| [Ardalis.Result](https://github.com/ardalis/Result/tree/182c134ef9c5dc0338bd44883bfc46bc7c66a75a) | 13 | 16,275 | 4,622 | 865 |

For each trusted snapshot, restore its root solution, then run the command twice with Release and automatic framework selection using .NET SDK 10.0.405. Compare both JSON files using `Get-FileHash`. These runs produced identical pairs, zero binding issues and no tracked changes. Check the extension call in `GuardAgainstDefault.cs` line 13 against `GuardClauseExtensions.Default<T>`, and the call in `BadResultService.cs` line 7 against `Result.Error(string)`. Counts describe these snapshots and toolchain only. They do not measure recall.

## Desktop and browser validation (Phase 4C)

Run from the repository root on Windows. The first command exercises the controlled workspace fixtures in Chrome or Edge. The second drives the launcher through WPF events with an isolated library, real child processes and a captured browser handoff.

```powershell
pwsh -File Analyzer/Test-WorkspaceAnalysis.ps1 -Explore
dotnet run --project tests/WorkspaceDesktop -c Release
```

To repeat the larger checks, append `-- path/to/GuardClauses.sln path/to/Ardalis.Result.sln` to the second command using the trusted snapshots above. Pass each printed HTML path to `pwsh -File Analyzer/Test-Browser.ps1 -WorkspacePage "path/to/Workspace.html"`. The browser tests operate on temporary copies and exercise search, outgoing and incoming calls, evidence, destination source and history. The desktop harness prints its temporary state directory for inspection.

| Solution | Analyze to browser handoff | HTML size |
| --- | ---: | ---: |
| GuardClauses | 13.6 s | 5.90 MB |
| Ardalis.Result | 26.8 s | 6.48 MB |

These are individual local timings with cached dependencies, automatic restore enabled and other checks running. They exclude browser startup. The page loads the semantic model and snapshots into memory, pages search and site results, and initially shows a window around the selected line. Large-scale indexing remains Phase 5 work.
