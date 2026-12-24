# Changelog

## 1.1.0 — Semantic completeness and dependency exploration

### Semantic analysis

- Expanded generic type and method reference indexing.
- Added explicit and target-typed constructors and constructor initializers to the call graph.
- Expanded tuple deconstruction, enum member and indexer coverage.
- Added parameter, type parameter, positional record member and primary constructor declarations.
- Added user-defined operator and conversion call indexing.
- Added event subscription, removal and array element access classifications.
- Corrected anonymous function and local function identities and lexical ownership.
- Added interface implementation and direct override relationships.
- Added statically inferred possible dispatch targets, distinct from direct calls.
- Added foreach, deconstructed foreach, await foreach and named catch declaration coverage.
- Expanded initialization, reference resolution and exception filter coverage.

### Source browser

- Qualified dependency graph labels with containing types.
- Added overload-specific parameter labels where needed.
- Aggregated relationship edges while preserving individual source sites.
- Improved depth-one graph readability.
- Added independent relationship filters and grouped relationship details.

### Validation

- 188 automated assertions across analyzer, completeness and browser suites.
- 124 local pipeline validation checks passed.
- Five semantic JSON reports verified as reproducible.
- Added automated browser testing using supported Chromium browsers.
- Corrected browser test synchronization and Windows file-sharing handling.
- Successful Windows continuous integration validation.

### Scope

SemanticLens remains a static C# project analyzer. Possible dispatch targets are inferred candidates, not runtime observations. Solution-wide analysis, comprehensive data-flow analysis and runtime tracing remain outside this release.

## 1.0.0 — Initial public release

- Roslyn semantic declaration and reference indexing.
- Call graphs and variable access classification.
- Self-contained interactive source browser and dependency explorer.
- Windows launcher with recent projects, output copying and log export.
- Regression suite, benchmark runner and source integrity checks.
- Independent SemanticLens branding and repository-relative installation.
