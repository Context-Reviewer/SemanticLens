# Product direction — 2026-12-24

SemanticLens is a local-first autonomous software intelligence platform for applications with or without original source. Its core must work independently of AI. The user selects an application or source directory, presses Analyze, and explores a persistent searchable semantic workspace. Technology detection, provider selection and analysis orchestration are automatic. Optional supported runtime observation correlates execution with static entities.

## Architectural boundaries

Separate technology discovery and orchestration from source, managed binary, native binary, IL2CPP, WebAssembly, SDK/external API and runtime observation providers. Roslyn remains first-class, but the shared model must not depend on Roslyn representations. Preserve language and engine details through explicit extensions. Provide framework extensions, persistent indexing, static/dynamic correlation and structured human/machine queries. Distinguish confirmed, reconstructed, inferred, observed and unresolved evidence with provenance; never promote inference to fact. Preserve original application files and report limitations.

## Post-Phase-4 priorities

1. Persistent technology-independent semantic infrastructure.
2. Automatic application discovery and orchestration.
3. Managed .NET binary analysis using established libraries.
4. Supported runtime instrumentation.
5. Runtime/static entity correlation.
6. Independently usable end-to-end application UI vertical slice.
7. Additional formats, runtimes, languages and frameworks.

Prefer a complete vertical slice over disconnected breadth. No future capabilities are implemented in Phase 4A.

## Unknown application acceptance benchmark

Provide a previously unseen application directory without application-specific scripts, manual pipelines or AI assistance. Automatically discover supported technologies, select providers, execute pipelines, recover available semantics, construct a persistent searchable workspace, report runtime observation capabilities and disclose unsupported, incomplete and uncertain findings. Where supported, correlate recorded execution with recovered entities. Preserve original files. Automate all technically reasonable operations.

## Phase 4A gate

Complete cycle diagnostics, duplicate assembly identity handling, solution mappings, reference property overrides, documentation, regression and CI verification. Do not reopen verified requirements without evidence of defects. Establish a traceable baseline only after acceptance. Keep development changes uncommitted until a coherent milestone is locally validated; remote CI necessarily follows a candidate commit and push to the development branch. No protected branch or release changes without authorization.
