# User guide

## Explore a project

Install the launcher with `./Launcher/Install.ps1` from PowerShell 7. Select a `.csproj` using Browse, then Analyze project. The browser opens automatically if that option is selected. The launcher remembers recent project paths in `%LOCALAPPDATA%/SemanticLens/settings.json`.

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

Restore the target project's dependencies before analysis. Benchmark accepts 3–20 measured runs after a warmup. Use `-SkipBuild` on Analyze only when the existing analyzer build is current. Regenerate after source edits; the HTML is a snapshot.

## Reports

`Analyzer/Reports/` contains analysis.json, references.json, calls.json, accesses.json, relationships.json, corresponding Markdown indexes, DIAGNOSTICS.md, SOURCE_BROWSER.html and PIPELINE_REPORT.json. Regression results live in `Analyzer/Tests/Results/`; benchmarks in `Analyzer/Benchmarks/`.

Reports can contain private source and absolute paths. Keep them local unless reviewed. The pipeline checks hashes of selected target source and project files, not every possible external dependency or MSBuild side effect.

## Troubleshooting

Install the SDK required by the target project, restore its dependencies and review compiler/workspace diagnostics. The launcher uses `pwsh.exe`. Do not force-stop active operations: report restoration could be interrupted. Do not run concurrent pipelines in the same installation. Backups may accumulate in `Analyzer/Backups/` and can be removed when no operation is running and no recovery is needed.

To uninstall, close the launcher, remove its desktop shortcut and delete the repository if no longer needed. Optionally remove its local settings directory. Preserve any reports you wish to keep first.
