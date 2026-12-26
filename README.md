<img src="Assets/Branding/SemanticLens.png" alt="SemanticLens logo" width="96" align="right">

[![Build and regression](https://github.com/Context-Reviewer/SemanticLens/actions/workflows/ci.yml/badge.svg)](https://github.com/Context-Reviewer/SemanticLens/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![.NET](https://img.shields.io/badge/.NET-10-512BD4)
![Platform](https://img.shields.io/badge/Platform-Windows-0078D4)


# SemanticLens

**See how your code connects.**

SemanticLens is a local, compiler-aware C# source exploration toolkit built on Microsoft Roslyn. It generates a self-contained HTML browser alongside JSON and Markdown reports, with an optional Windows desktop launcher.

[Desktop guide](docs/USER-GUIDE.md) | [Workspace discovery guide](docs/WorkspaceDiscovery.md) | [Cross-project analysis](docs/WorkspaceAnalysis.md) | [Semantic contracts](docs/SemanticContracts.md) | [Product roadmap and acceptance test](docs/ProductDirection.md)

## Features

- Saved project and solution workspaces, cross-project navigation, variant filters and inspectable evidence.
- Searchable declaration and reference indexes with semantic symbol identities.
- Incoming and outgoing calls, including constructors, operators, conversions, overload resolution and recursion.
- Variable access classification, including event subscriptions, array element mutations and iteration variables.
- Interface implementation, override and possible dispatch-target relationships.
- Interactive dependency graphs with qualified labels, aggregated edges and independent relationship filters.
- Semantic identities for parameters, type parameters, anonymous functions and local declarations.
- Syntax-highlighted source snapshots, folding and navigation history.
- Automated regression tests and repeatable performance benchmarks.

## Screenshots

### Semantic source browser

Explore declarations, references, method calls and variable
accesses alongside syntax-highlighted source code.

![SemanticLens source browser](Assets/Screenshots/source-browser.png)

### Interactive dependency explorer

Visualize incoming and outgoing symbol relationships,
with adjustable traversal depth and relationship filters.

![SemanticLens dependency explorer](Assets/Screenshots/dependency-graph.png)

### Windows desktop launcher

Analyze projects, run regression tests, benchmark performance
and access generated reports from a dedicated desktop interface.

![SemanticLens desktop launcher](Assets/Screenshots/launcher.png)


## Quick start

Requirements: Windows, .NET 10 SDK, PowerShell 7 (`pwsh`), and a modern browser. Target projects must be loadable by MSBuild with their required SDKs and dependencies installed. Git is needed for cloning, not for analysis.

From the repository root in PowerShell 7:

```powershell
.\Launcher\Install.ps1
```

The installer builds the framework-dependent WPF launcher, creates a SemanticLens desktop shortcut and opens the application. Browse to a trusted `.csproj`, `.sln` or `.slnx` and choose **Analyze**. Reopen results from **Saved workspaces**. The expandable single-project tools retain the classic browser shown above. Keep the repository in place after installation.

Alternatively, try the included example without installing the launcher:

```powershell
dotnet restore .\examples\Demo\Demo.csproj
.\Analyzer\Analyze.ps1 -Project .\examples\Demo\Demo.csproj -Open
```

Classic reports go to `Analyzer/Reports/`. Desktop workspaces are saved under `%LOCALAPPDATA%/SemanticLens/Workspaces/`. See the [user guide](docs/USER-GUIDE.md) for navigation, tests and benchmarking.

## Validation

SemanticLens v1.1.0 passed 188 automated assertions: 66 analyzer regression checks, 97 semantic completeness checks and 25 browser behavior checks. Local validation also passed 124 pipeline checks. All five semantic JSON reports were byte-identical across repeated regression fixture runs. Windows GitHub Actions validation passed. These are controlled tests, not a guarantee of correctness for every C# project.

```powershell
.\Analyzer\Test-Analyzer.ps1
.\Analyzer\Test-Completeness.ps1
.\Analyzer\Test-Browser.ps1
.\Analyzer\Test-WorkspaceDiscovery.ps1
.\Analyzer\Test-WorkspaceAnalysis.ps1 -Explore
.\Analyzer\Test-ProviderContracts.ps1
dotnet run --project tests/WorkspaceDesktop -c Release
```

## Scope and privacy

SemanticLens is a static source analyzer, not a debugger or decompiler. It does not establish actual runtime execution paths or values. Possible dispatch targets represent statically inferred candidates, not observed runtime calls. Reflection, dynamic invocation, indirect mutations and interprocedural effects may be incomplete. Workspace analysis flags incomplete results and exposes diagnostics. Classic project validation can fail on compiler errors or workspace diagnostics.

Analyze only trusted projects: MSBuild project evaluation and restore are not sandboxed. Reports embed source text, symbol information and paths; do not publish them without review. The launcher stores recent project paths locally. Run only one operation against a given analyzer installation at a time.

## License

MIT. See [LICENSE](LICENSE) and [third-party dependency information](THIRD-PARTY-NOTICES.md).
