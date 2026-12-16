# Phase 1: local context provider evaluation

## Decision

Keep the deterministic Mkx contract plus direct source paths as the default. It works on a renamed template with no provider configured, avoids a persistent index and caps the result (default 12 locations, max 30). A graph is an optional navigation aid, not proof of C# bindings, policy enforcement, DI activation, EF behavior or build impact. The compiler, evaluated MSBuild graph, inspected source and behavior tests stay authoritative.

For precise repeated C# lookups, a warm Graphify graph and its terse def command are useful; Codebase Memory can provide broader structural queries, snippets and call paths, especially if its local daemon is already available. Do not run both by default. Choose a provider only where its capability adds evidence. No external provider is installed or configured by Mkx.

## Local experiment

Windows, tracked-source archives of Mkx 60c6358 and Yarat ca7c44c. Codebase Memory 0.10.8 used fast indexing and bounded 8-result queries; Graphify 0.9.129 used code-only extraction with two workers and terse def queries. Code only: no LLM backend or source upload. These are one-shot wall-clock observations, not a general ranking. The Mkx Graphify rebuild was incremental; the Yarat Graphify rebuild was a cold 946-file extraction. Other verification tasks were active on the host.

| Observation | Mkx | Yarat |
|---|---:|---:|
| Codebase Memory index | 66.32 s | 30.43 s |
| Codebase Memory one-shot query | 13.74–15.85 s, 2.4–4.2 KB | 13.30–13.96 s, 1.5–4.4 KB |
| Graphify extraction | 19.10 s incremental | 83.94 s cold |
| Graphify successful terse query | 0.72–0.93 s, 129–1,218 bytes | 1.09–1.13 s, 121–1,105 bytes |

Both found the shared AppPolicyProvider in both projects, and both found the Mkx application’s SampleItemService. Graphify sometimes returned duplicate declarations at an attribute line rather than at the signature. Phase 1's follow-up requires an anchored declaration-like line, not a match inside a comment or a mere symbol reference. It drops unsupported anchors rather than guessing. For broad Orders, the response included Razor code-behind, policy and repository/specification paths but did not establish that the exact application service or Razor markup was exhaustively covered. The generic OrderService label did not name Yarat’s real SalesOrderService; precise names matter. Codebase Memory could include generated graph cache JSON when present: use clean separate checkouts or vendor file filters. Graphify also reported one Mkx Compose YAML extraction warning; do not infer complete coverage.

The bounded Mkx importer successfully verified two Codebase Memory locations and one Graphify location against the same tracked Mkx sources. Direct lookup is retained for missing and stale locations. Tests cover changed source hashes and mismatched revisions.

## Optional offline handoff

1. Use a trusted local installation and index an isolated checkout. Do not enable hosted/semantic providers without explicit approval. For Graphify set GRAPHIFY_NO_AUTO_REFRESH=1 to prevent its CLI from updating installed agent skills. Use its code-only mode when evaluating application source. Do not run Codex/Gemini hooks or install subcommands just to evaluate it.
2. Capture one bounded Codebase Memory search_graph result using grouped JSON, or one terse Graphify def result for a named symbol. This is not a whole graph export.
3. Run scripts/import-mkx-provider-index.ps1 with -Provider, -IndexedRoot, -Revision (exact indexed Git SHA), -InputFile and a new -OutputFile. For Graphify also pass -Symbol. The script selects only existing local source anchors, verifies the symbol line and hashes the indexed file; do not export old results as if generated against new source.
4. Pass the output to mkx context --feature NAME --provider-index PACKET --json. Mkx checks revision, file hash and source anchor again against one local byte snapshot; missing, unreadable, invalid or stale data falls back to direct local source. Never commit full graphs, caches or secret material.

The normalized shape is provider-index.schema.json. Tool docs: [Codebase Memory](https://github.com/DeusData/codebase-memory-mcp/blob/main/README.md) and [Graphify](https://github.com/Graphify-Labs/graphify). Scope and measured cost are specific to the named versions, not guarantees for a different configuration.
