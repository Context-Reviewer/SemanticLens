# Workspace discovery (Phase 4A)

Build the analyzer, then run:

```powershell
dotnet Analyzer/bin/Release/net10.0/SemanticLens.Analyzer.dll discover path/to/App.sln workspace.json Release AnyCPU
```

An optional final target framework argument selects an exact framework for each root. Use a fresh output path. Inputs must be trusted: MSBuild evaluation can execute property functions and load SDK resolvers. No build targets are explicitly invoked.

Exit 0 means discovery and all recorded selections succeeded; 2 means an incomplete manifest; 1 means a command or fatal error. All evaluated variants are inspected, not just selected roots.

## Identities (schema 3)

| Identity | Represents | Where |
| --- | --- | --- |
| Project | The project file, by input-relative path | `Projects[].Id` |
| Evaluation | A project plus its effective MSBuild global properties | `Projects[].Evaluations[].Id` |
| Variant | An evaluation plus a target framework | `Projects[].Evaluations[].Variants[].Id` |

IDs are workspace-relative, not globally unique. `ReferenceResolutions` link source and target evaluations and variants by ID. Cycles are detected between variants, so a project that reaches a different evaluation of itself is not a cycle.

## Reference properties

A referenced project is evaluated with the properties MSBuild would pass to it:

1. The referencing project's global properties, except `TargetFramework`.
2. `SetConfiguration`, `SetPlatform` and `SetTargetFramework`; or `Properties`, which replaces all three.
3. `AdditionalProperties`.
4. Removals from `UndefineProperties` and `GlobalPropertiesToRemove`, which win over every assignment.

The result applies to that project's own references too. For a solution input, projects in the solution use their mapped configuration and platform. Projects outside it receive neither property and use their own defaults, as in a solution build. Build inclusion is not a filter for discovery.

A requested framework selects a variant and is not proof of compatibility. A single-target project ignores one from `AdditionalProperties`; only `SetTargetFramework` forces it. Invalid property syntax is reported as `metadata-override-invalid`. Each project is limited to 64 evaluations by default (`--max-evaluations=<count>` changes it), because properties can grow around a reference loop; reaching the limit is reported and causes exit 2.

## Framework selection

Each root records its framework, status and reason. `SelectedVariants` lists every variant the selection needs, including dependencies.

| Reason | Meaning |
| --- | --- |
| `requested` | The framework given on the command line |
| `only-framework` | The project has one framework |
| `referenced-by-selected` | The newest framework that selected projects resolve to |
| `newest-supported` | The newest framework the installed SDK supports |

Projects that nothing in the solution references choose first, and their references follow NuGet compatibility rules. "Newest" prefers .NET, then .NET Standard, then others; platform-neutral frameworks win ties. Multi-targeting alone does not make a manifest incomplete. A project whose only choice is newer than the SDK is reported as `unsupported-by-sdk` and causes exit 2. One project can need several frameworks when its consumers resolve differently.

## Solution properties

For a solution input, `BuildingSolutionFile`, `SolutionDir`, `SolutionExt`, `SolutionFileName`, `SolutionName` and `SolutionPath` are set as in a solution build. They are listed in `SolutionProperties` without values. An evaluation shows one only when a reference changed it; a null value means it was removed. Manifests therefore do not depend on where the workspace is stored, unless a project puts a path in its own reference properties.

## Checking against MSBuild

`Analyzer/Compare-MSBuild.ps1` generates random project references and compares discovery with real MSBuild. It is a development tool, not part of CI. Pass `-Seed` to repeat a run.

## Limits

This is not a cross-project semantic analysis or a guarantee that MSBuild can build the workspace. Resolved variant cycles are reported with a closed path and cause exit 2. Assembly-name collisions are reported without merging project IDs; these are name collisions, not proof of identical full assembly identities. Only evaluation-time references are read: references added by targets are not, including the transitive project references NuGet adds to SDK projects. `CurrentSolutionConfigurationContents` is not set. Existing single-project analysis and report formats are unchanged.
