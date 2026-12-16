# Mkx.Templates.Blazor Phase 1 evidence

Date: 2026-12-16. Local Windows checkout; baseline Git revision 60c6358. All work was isolated from production; migration generation was design-time in disposable projects. No publish, push or NuGet release was performed.

## Delivered scope

| Roadmap | Implemented |
|---|---|
| MKX-101 | Daily versus full-release verification policy in the generated guides; existing Release script and test inventory remain intact. |
| MKX-102 | Independent optional Mkx.Tools 0.1.0 .NET tool, separate CI/release workflows, pinned local manifest and isolated package-install checks. |
| MKX-103 | Explanatory plan, smart/full runs, Git staged/unstaged/untracked and base comparison, evaluated MSBuild dependencies, targeted test and Node mapping, nonzero TRX/TAP evidence, bounded JSON with output logs, safe fallback for unknown impact. |
| MKX-104 | Typed feature generation from schema v1, Microsoft/Blazor and existing Mkx conventions, preview/partial/artifact overrides, protected endpoints, explicit operations/types/filters/sort/relationships, no silent overwrite, no database update. |
| MKX-105 | Guard for evaluated layer dependencies and focused route/policy/persistence/async/DI conventions, with explicit documented exceptions; not a verifier for business authorization. |
| MKX-106 | Native bounded agent context, tested provider import with SHA/revision/source anchoring, and local comparison of optional providers. See provider-evaluation.md. |

The original root ROADMAP.md remains separate from template-content. Tool implementations, editor specs, benchmark scripts and release tooling are maintainer-only. Generated applications receive only optional context mapping data and updated usage guides; no new runtime or AI dependency.

## Verification benchmark

The unchanged full-run policy was compared to the scoped runner on the same Windows checkout with warm Release artifacts. One completed sample, with actual tool plans and test evidence. The changed-path selectors simulate verification scope without changing the files. Counts below are executed checks; discovery subprocesses are not in the command count. Wall-clock timings include planner startup, not a token or billing estimate.

| Scenario | Seconds | Build commands | .NET tests | Node tests | Verification commands |
|---|---:|---:|---:|---:|---:|
| Full baseline | 93.181 | 1 | 93 | 74 | 3 |
| Documentation review | 0.382 | 0 | 0 | 0 | 0 |
| One mapped JS helper | 1.092 | 0 | 0 | 2 | 1 |
| Mapped native Razor form | 24.334 | 1 | 3 | 0 | 2 |
| Mapped sample CRUD, two test classes | 56.644 | 1 | 41 | 0 | 2 |
| Shared authorization change | 91.482 | 1 | 93 | 74 | 3 |

The mapped Razor check took about 74% less wall time in this run; narrow JS ran no .NET build. The shared-authorization scenario deliberately retained all 167 tests. The existing template's before-change full package verification (including source, both generated variants and first restores) also passed in 315.51 seconds; that different three-solution workflow is not the chart baseline. Follow-up full-package elapsed times are not a speed target and are not comparable across concurrent loads.

Using the final packaged CLI, SampleItems returned 12 of 22 candidates (2,879 JSON bytes, tool-internal 890 ms). Orders on Yarat returned 12 of 150 candidates (2,470 bytes, 615 ms), including the actual Razor page, domain type, service, controller and contract. The API is a bounded locator, not full source hydration. No token-quota, cross-model or manual implementation percentage was measured.

In separate fresh generated applications, the packaged scaffolder applied WarehouseBin in 6.576 seconds (20 new files, 3 registration patches, 3,455 JSON bytes) and CatalogRule in 6.940 seconds (20 new files, 2 registration patches, 3,542 bytes). This measures the generation step, not test or human/agent completion time.

Reproduce via scripts/benchmark-tools.ps1 after a Release build of the developer tool, preferably on an idle host. Use -Samples 3 for repeated measurements; label machine and load whenever reporting timings.

## Validation boundary

The 19 developer-tool checks include real Git rename/staging/base cases, verification mode selection and MTP class queries, TRX evidence, architecture diagnostics, context relevance/freshness, safe partial scaffolding, conflict avoidance and rollback ownership. The final Release template workflow passed package inspection, isolated installation and generation without leaking developer artifacts and with a stable template identity. Source, default and no-sample variants passed 93, 93 and 81 .NET tests respectively, plus 74 Node tests each. The complete packaging workflow took 344.93 seconds on this run.

The isolated Mkx.Tools package ran both as a tool-path install and a pinned local manifest. Its two scaffold pilots built without warnings:
- WarehouseBin with the sample: 4 focused tests, 97 full .NET tests and 74 Node tests passed.
- CatalogRule without the sample: 4 focused tests, 85 full .NET tests and 74 Node tests passed. The full step was resumed after a transient build exit without a build diagnostic; the unchanged pilot passed with build-server reuse disabled.

The pilots also covered preview without writes, partial generation, an explicit blueprint override, no-op reapplication, preservation of a conflicting developer edit, guard, migrations/model compatibility and in-process API permission/persistence behavior. The original root roadmap had the same SHA-256 before and after the task. No claim is made about the NuGet OIDC publish step on GitHub (not triggered), a physical browser/device performance test, or real database deployment.

## Adaptive follow-up: same checkout, five paired local CLI runs

The original Phase 1 tool was compiled before changing it. Both DLLs ran on the same Windows checkout, in alternating order, without model calls. Each number is the median wall time of five calls with warm OS caches. Byte counts are tool JSON payloads in the first sample, not model-visible/wrapped bytes, tokens or billing.

| Scenario | Before → after | JSON bytes | Acceptance |
|---|---:|---:|---|
| Explicit documentation plan | 0.350 → 0.327 s | 323 → 448 | 5/5 → 5/5; no process checks |
| Small mapped JS | 0.985 → 0.990 s | 912 → 1,037 | 5/5 → 5/5; exactly two Node tests, no .NET build |
| Shared auth verification plan | 0.349 → 0.346 s | 1,797 → 1,922 | 5/5 → 5/5; both retain full scope |
| Native feature context | 1.141 → 0.727 s | 2,879 → 2,388 | 5/5 → 5/5; all five anchor roles |
| Native diff context | 1.083 → 0.624 s | 1,546 → 973 | 5/5 → 5/5 |
| Domain-only scaffold preview | 4.945 → 1.536 s | 693 → 655 | 5/5 → 5/5; one proposed domain file, no writes |
| Feature context with malformed optional index | 1.078 → 0.825 s | 166 → 2,501 | 0/5 → 5/5; a short error becomes useful local evidence |

Feature lookup took about 36% less wall time and returned 17% fewer JSON bytes. Diff context took about 42% less time and returned 37% fewer bytes in this checkout. A domain-only preview took about 69% less time; it evaluates just the domain and SDK domain projects, and does not require other registrations. The JS smoke was effectively unchanged across this small sample, and verification JSON grew by 125 bytes because it names the exact evidence scope. The malformed-index row compares a failure to a successful fallback, so the extra bytes are intentional. No token or quota figure was observed.

The updated workflow leaves known paths and cheap native checks alone. Explicit full skips Git and graph discovery. Incomplete diffs, renamed/deleted inputs, stale mappings or ambiguous test ownership do not masquerade as a successful narrow check. Direct source remains available when an optional index fails. A scaffold preview can be pinned by plan hash, and an API-only preview does not modify policies owned by the contracts group, and no apply done with a changed plan is reported as successful. Use [the measurement protocol](agent-benchmark.md) for reproducible CLI measurements and a separate, authorized end-to-end model A/B.

### Follow-up validation

- **31/31** CLI checks passed, including missing Git, unresolved merge, deleted/renamed paths, stale/multiple test mappings, bounded Unicode output, invalid provider packets, preview drift and truly scoped domain-only generation.
- The original source's Release verification finished with **93 .NET + 74 Node tests**, zero build warnings or errors.
- `scripts/verify-tools.ps1 -ScaffoldSmoke` passed end to end using the actual isolated package and pinned local manifest. The generated Warehouse application (with sample) passed **4 focused**, **97 full .NET** and **74 Node** tests. The generated Catalog application (no sample) passed **85 full .NET** and **74 Node** tests. Both used a single Release build with warnings treated as errors. The design-time EF restore/migration prerequisite is retained; no database was updated.
- The template ZIP independently contained the updated guidance and no roadmap, tool code or benchmark artifacts. The packaged CLI returned the template repository gate without redundantly building the application. An explicit local packet was verified against a real SampleItemService declaration; the packaged malformed-packet test also fell back to source within the advertised byte budget.

No commit, push, publication, model call or product deployment was performed in this follow-up.
