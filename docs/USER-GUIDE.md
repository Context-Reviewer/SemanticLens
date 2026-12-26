# User guide

## Explore a project or solution

After [installation](../README.md#quick-start), open **SemanticLens** from the desktop. Choose **Browse**, select a trusted C# project (`.csproj`) or solution (`.sln` or `.slnx`), then press **Analyze**. MSBuild can run project code. The launcher prepares the analyzer, restores dependencies, discovers projects, resolves relationships and opens the workspace in your default browser. Clear **Open browser after analysis** to save without opening.

**Analysis options** defaults to Release, AnyCPU and automatic framework selection. Type another configuration or platform for custom solutions. Leave the framework automatic for mixed solutions. An exact framework such as `net8.0` applies to every root. Clear **Restore dependencies** for already restored inputs or to attempt partial analysis after a restore failure. The log records each stage. **Cancel** stops workspace processing and leaves earlier reports intact. Restore may already have changed intermediate files.

## Navigate the workspace

- Search by name, signature, assembly or project path. Use the origin and kind lists to narrow results. Press Enter to open the first match. Back and forward arrows revisit entities and diagnostics.
- Select a project, configuration or framework to narrow results. Declarations list their variants. Relationships are filtered by the configuration and framework that supplied the evidence. The project filter keeps links across the selected project's boundary. Follow a link outside the selection and use **Clear filters** to explore that project fully.
- The calls graph shows callers on the left and callees on the right. Select a node to recenter. Up to five neighbors per side appear above the paged site list. The number beside a node counts matching relationship records. Switch tabs to inspect references, accesses, implementations and overrides.
- Select **Evidence** to inspect the provider, basis, source site and bound target variant. Expand **Inferred dispatch** to inspect candidates and shared host evidence. A static possibility does not establish that a call ran.
- Click a declaration path or site to see its saved source. Underlined line numbers list targets on that line. Long files open around the selected line. Use **Show entire file** for more context. External and synthesized symbols can have metadata and relationships without an indexed declaration.
- Open **Diagnostics** to review project variants, build problems, unresolved syntax, ambiguous candidates and external assemblies. A complete build can contain unresolved dynamic bindings. Incomplete workspaces can omit entire projects. Check the diagnostics before drawing conclusions.

## Reopen saved workspaces

Select a dated entry under **Saved workspaces** and press **Open**. **Folder** opens its directory. Results stay under `%LOCALAPPDATA%/SemanticLens/Workspaces` until you remove them. Recent input paths are stored in `%LOCALAPPDATA%/SemanticLens/settings.json`. Reopening does not invoke a build.

**Import** opens a trusted existing `Workspace.html` directly. For an older Phase 4B folder with no HTML, select either `semantics.json` or `workspace.json` with its matching file beside it. The launcher saves an offline browser without source text. Reanalyze to capture new snapshots. For a standalone schema 2 report that does not require discovery, select its `semantics.json` alone. The browser labels original source, reconstructed locations, metadata and address information separately. A recorded observation is limited to the indicated recording. SemanticLens does not capture execution in this version. Reports can contain private code, diagnostics and project paths. Review before sharing.

## Classic single-project browser

Expand **Single-project reports, tests and benchmarks**, select a `.csproj` and choose **Analyze project**. This workflow retains the original reports and interactive dependency explorer.

In the browser, use the left explorer to search declarations, the center panel to read source, and the right inspector to examine references, calls and accesses. Select a declaration and follow source links to the relevant line. Enable local and parameter declarations when investigating method-local state, parameters, iteration variables and exception variables. Use folding and navigation history to manage context.

Open the dependency explorer from the inspector. Start at depth one; increase depth only as needed. Nodes are labeled `Type.Member`, with parameter types where overloads are visible together. At depth one, only links to the selected symbol are drawn. A line with alternating colors combines several relationship kinds; its number counts source sites, which the sidebar lists. Dashed PossibleTarget links are destinations that static types allow, not observed calls. Filter each relationship kind independently, select a node to change the root, and use zoom, pan and fit to navigate. The graph is a static relationship view, not an execution trace.

## Interpret accesses

- Initialization: declaration initializers and supported iteration, deconstruction and exception variable bindings.
- Read / Write: direct access or assignment.
- ReadWrite: compound assignment or increment/decrement.
- ReadConditionalWrite: null-coalescing assignment.
- RefArgument / OutArgument / InArgument: argument passing mode, not proof of a particular runtime mutation.
- RefAssignment / NameOnly: reference assignment or name-only usage where detected.

- EventSubscribe / EventUnsubscribe: event handler registration and removal.
- ElementWrite / ElementReadWrite / ElementRefArgument: supported array element mutations and reference argument accesses.

Array element accesses are distinguished from assignments to the array reference itself. Indirect mutations, aliasing and interprocedural effects are not comprehensively modeled.

## Command line

```powershell
./Analyzer/Analyze.ps1 -Project ./examples/Demo/Demo.csproj -Open
./Analyzer/Test-Analyzer.ps1
./Analyzer/Test-Completeness.ps1
./Analyzer/Test-Browser.ps1
./Analyzer/Benchmark.ps1 -Project ./examples/Demo/Demo.csproj -Runs 5
```

Restore the target project's dependencies before classic analysis. Benchmark accepts 3â€“20 measured runs after a warmup. Use `-SkipBuild` on Analyze only when the existing analyzer build is current. Regenerate after source edits; the HTML is a snapshot.

## Reports

`Analyzer/Reports/` contains analysis.json, references.json, calls.json, accesses.json, relationships.json, corresponding Markdown indexes, DIAGNOSTICS.md, SOURCE_BROWSER.html and PIPELINE_REPORT.json. Regression results live in `Analyzer/Tests/Results/`; benchmarks in `Analyzer/Benchmarks/`.

Reports can contain private source and absolute paths. Keep them local unless reviewed. The pipeline checks hashes of selected target source and project files, not every possible external dependency or MSBuild side effect.

## Troubleshooting

Install the SDK required by the target project, restore its dependencies and review compiler/workspace diagnostics. The launcher uses `pwsh.exe`. Let classic report operations finish so backups can be restored. Do not run concurrent pipelines in the same installation. Backups may accumulate in `Analyzer/Backups/` and can be removed when no operation is running and no recovery is needed.

To uninstall, close the launcher, remove its desktop shortcut and delete the repository if no longer needed. Optionally remove its local settings directory. Preserve any reports you wish to keep first.
