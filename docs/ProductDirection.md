# Product direction

SemanticLens is evolving into a local-first software intelligence platform. A user selects a source or application directory, presses **Analyze**, and explores a persistent, searchable workspace. SemanticLens identifies the technologies and chooses the tools automatically, even when original source is unavailable. The user can then opt into supported runtime observation. The entire workflow must work without AI.

## Roadmap

| Phase | Outcome |
| --- | --- |
| 4A | [Discover projects and resolve solution configurations and reference variants](WorkspaceDiscovery.md). |
| 4B | [Resolve semantic relationships across projects](WorkspaceAnalysis.md) while preserving project and variant identity. |
| 4C | [Explore a unified workspace through the desktop application and browser](USER-GUIDE.md). |
| 4D | [Consolidate the technology-independent semantic model and its extension points](SemanticContracts.md). |
| 5 | Persist indexes and scale search and navigation to larger workspaces. |
| 6 | Discover applications and orchestrate applicable providers automatically. |
| 7 | Recover managed .NET types, methods and call relationships using established libraries. |
| 8 | Offer supported launch or attach options and record execution with user consent. |
| 9 | Correlate execution with static entities and explore both in the same interface. |
| 10 | Extend binary coverage to IL2CPP, WebAssembly and native applications. |
| 11 | Add source language adapters. |
| 12 | Add framework and SDK knowledge. |
| 13 | Refine the autonomous desktop experience across supported technologies. |
| 14 | Expose structured queries and operations to optional AI and agent clients. |

Deliver the desktop workflow incrementally. Each milestone should be usable on its own.

1. **Understand source code (4A through 5).** Open a solution, follow calls across projects, close the application and reopen the indexed workspace.
2. **Understand compiled applications (6 and 7).** Select an unfamiliar managed application folder and explore recovered code through the same interface.
3. **Understand actual behavior (8 and 9).** Record a supported execution, navigate from events to recovered methods and inspect discrepancies. Demonstrate this workflow before expanding technology coverage.

## Architecture review from 4B onward

Use these questions when reviewing changes. Introduce boundaries as working features need them.

- **Can another provider contribute the same kind of result?** Keep Roslyn a first-class C# provider. Keep its symbols and syntax trees inside the provider. Shared identities, relations, indexes and queries must work without Roslyn. Use explicit extensions for language, engine and framework details.
- **Who selects and runs the tools?** Separate discovery and orchestration from source, managed binary, native, IL2CPP, WebAssembly, SDK, external API and runtime providers. Prefer established tools such as ILSpy, Ghidra or Cpp2IL where appropriate. Avoid application-specific pipelines.
- **What supports each claim?** Retain the provider, input or recording, location and relevant variant for each piece of evidence. Distinguish confirmed, reconstructed, inferred, observed and unresolved relationships. A possible dispatch target stays inferred. A trace adds an observation for that run. Preserve both records and any ambiguity. Recovered code must be identifiable as reconstruction.
- **Can people and tools inspect the same evidence?** Use shared structured queries for desktop navigation, persistent search, execution correlation and machine clients. Surface incomplete results and unsupported inputs in each interface.

## Unknown application acceptance test

Start with a previously unseen managed .NET application directory, no source, an empty index and AI disabled. Record input file hashes. Use no application-specific scripts, manual format selection or preconfigured analysis pipeline.

1. Select the directory and press **Analyze**. Verify the detected runtime, assemblies, selected providers and reasons for skipped work.
2. Find a recovered type and method, follow a call and inspect its provenance. Reopen the workspace and repeat the search without reanalysis.
3. Inspect the available observation options and limitations. Analysis alone must never launch the application.
4. Where supported, explicitly launch or attach, exercise a known path and record execution. Navigate from a recorded event to its recovered method. Retain ambiguous or unmatched events and explain why they could not be linked.
5. Verify that the original files are unchanged. Include an unsupported or incomplete input and check that the interface reports the gap and preserves usable results.

Record the input version, provider versions, coverage, limitations and evidence for each step. An unsupported runtime can demonstrate accurate capability reporting. Passing the full workflow requires a supported recorded run with a verified correlation.

## Phase 4A baseline

[79793ba](https://github.com/Context-Reviewer/SemanticLens/commit/79793ba72f3dfb4a9790e635e5601b0e01723e7b) is the discovery baseline. [Windows CI](https://github.com/Context-Reviewer/SemanticLens/actions/runs/51689055607) passed both builds, regression, completeness, browser, 68 discovery checks, example analysis and repository cleanliness. Discovery covers closed variant cycles, distinct projects with colliding assembly names, solution mappings and reference overrides. See [schema 3 and its limits](WorkspaceDiscovery.md) before interpreting a manifest.

Reopen accepted requirements only with evidence of a defect. Validate coherent changes locally before committing, then verify remote CI on the development branch. Protected branch and release changes require separate authorization.
