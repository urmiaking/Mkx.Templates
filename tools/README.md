# Mkx.Tools

Optional developer CLI for .NET 10 Mkx Blazor solutions. It is a separately versioned NuGet .NET tool; it is not part of the template package, the generated solution, or application runtime. The current tool supports version 1 of the optional mkx.project.json contract. Existing projects may use inferred roles without adding a contract. Run from a trusted local checkout.

## Install or build locally

The [consumer quickstart](NUGET.md) is the README displayed by a published Mkx.Tools package. In a generated project, keep its existing `dotnet-tools.json` manifest (including the EF tool). After Mkx.Tools is available in your feed, install or pin it explicitly:

    dotnet tool install Mkx.Tools --local --version 0.1.0
    dotnet tool run mkx -- doctor --json

Run dotnet new tool-manifest only if the project has no local manifest yet. From this repository, use dotnet run --project tools/Mkx.Tools -- doctor, or use scripts/verify-tools.ps1 to pack the CLI and test it against an isolated feed and local manifest. The generated app never installs, launches or updates this tool.

Tool publication is independent of the template. The [publish workflow](../.github/workflows/publish-tools.yml) responds to mkx-tools-vMAJOR.MINOR.PATCH tags matching the Version in Mkx.Tools.csproj, and verifies before publishing. Set up NuGet Trusted Publishing for this workflow before the first public package. Merging to master alone publishes neither package. Template releases require a separate release-* tag; see the repository release guide.

## Verify only what is justified

    mkx verify --plan --json
    mkx verify --smart --base origin/master
    mkx verify --plan --file src/YourProject/SomeFile.razor
    mkx verify --full

Do not launch Mkx for a known file, a trivial diff review or an obvious native check. Use `--smart` once when the optional tool provides a better verification scope. Use `--plan` only for a decision or handoff, not as a mandatory first call. `--file` skips Git entirely and considers only the paths supplied; list the complete relevant set. Clean Git and documentation paths produce `no-changes` and `review-only` respectively, neither of which means tests passed.

Smart uses Git's read-only status, including staged, unstaged, untracked, deleted and renamed paths, with optional base comparison. For mapped .NET changes it uses a time-bounded evaluated project graph and builds once. Unavailable/incomplete Git, stale Node mapping or an uncertain dependency graph can expand to full. Discovered merge conflicts block. A failure stops; fix or consciously escalate, rather than running an automatic retry. Test receipts require nonzero TRX or TAP execution. Logs stay in a separate temporary directory, not in model context.

If full solution verification is required, go straight to `--full`. Without selectors it skips Git and graph discovery. Release remains the default; an explicit Debug full run is not release evidence. In this template repository a detected packaging change points to `scripts/verify-template.ps1`, which already checks the source and both generated variants. Tool-only changes point to `scripts/verify-tools.ps1`. A smart result of `external-check-required` (exit 2) means to run that gate, not launch a redundant app build. Real browser behavior, SQL deployment and authorization still require separate evidence where relevant. Use a trusted checkout; the contract contains paths/test names, never arbitrary commands.

## Get small packets of context

    mkx context --feature SampleItems --limit 10 --max-bytes 2400 --json
    mkx context --changed --base origin/master
    mkx guard --json

Use a known path or `rg` first. A native feature query lists source candidates without reading Git status; a diff query reads status without walking the source tree. The default JSON cap is 3,584 UTF-8 bytes (excluding the terminal newline); fewer returned locations does not establish exhaustiveness. `--details` adds optional layout, mappings and guide references inside the same cap. `confidence` distinguishes path hints, matched source anchors and Git paths, not probabilities. Read the actual files you need; do not copy the whole source or logs into prompts.

A third-party index is strictly opt-in. Use it when repeated relationship/symbol questions repay the local extraction, not as a prerequisite. Invalid, missing or stale packets fall back to direct paths. See [the provider evaluation](provider-evaluation.md). Compiler/MSBuild results and inspected source remain authoritative. Use `guard` when changing architecture boundaries, API routes, policies or DI; it does not prove business authorization. Exceptions must name an exact path, rule and reason.

## Scaffold the repetitive parts, then review the feature

    mkx scaffold --spec ./warehouse-bin.json --json
    mkx scaffold --spec ./warehouse-bin.json --only domain,contracts
    mkx scaffold --spec ./warehouse-bin.json --apply --expect-plan PREVIEW_SHA256

Schema v1 is defined in feature.schema.json. See samples for a complete editable workspace and a different self-referencing feature. Set entity/collection/route and label; list typed fields and requirements; opt in to bounded search, sortable columns, exact filters, navigation and audit. Choose operations independently; native UI requires list. New features get explicit view/manage capabilities unless configured to reuse existing registered ones. Review permissions and attribute scanning when integrating. The tool doesn't invent tenant rules, default policy grants, SQL migrations or company-specific workflows.

Use full generation for a conventional new feature; for custom behavior, use `--only` for the groups that fit and write business rules/UX by hand. Partial output may need prerequisites. For example, domain-only generation does not evaluate unrelated projects, and API-only does not edit shared policy registrations; those belong to the contracts group. Preview reports action scope and checks to consider, without writes. For a reviewed preview, pass its `planId` as `--expect-plan` with the same arguments. If relevant registrations, options or blueprint output have drifted, apply refuses to write. You don't need a second preview just to run an unchanged, familiar specification. Apply preserves conflicting customized source and never starts EF. A second identical unpinned apply is a no-op. For a source-only override, pass a trusted directory containing NAME.tmpl for a selected artifact basename; tokens are [[CONTENT]], [[ENTITY]], [[COLLECTION]] and [[ROOT_NAMESPACE]]. The blueprint cannot choose destination paths or execute scripts. Review customized source before build.

After a persistence change, explicitly create/review a migration using the feature project's EF tooling and validate on appropriate isolated data. Make product-specific UX and rules yours. Generated tests use the template's own test host (SQLite, no production credentials); add fixtures for required external relationships and domain rules specific to your project.

## Build and verify

See [Phase 1 evidence](phase-1-report.md) for timings and validation, [the measurement protocol](agent-benchmark.md) for separating tested local savings from unmeasured model usage, and the proposed [model routing RFC](model-routing-rfc.md) for the optional roadmap analysis (no runtime routing CLI is implemented yet).

    dotnet run --project tools/Mkx.Tools.Tests -c Release
    ./scripts/verify-tools.ps1
    ./scripts/verify-tools.ps1 -ScaffoldSmoke

The smoke option generates two differently named templates, with and without the sample, runs the real packaged tool and builds/tests the generated features. It uses an isolated template hive, manifests and temporary folders. It only generates migration source, not live database updates.
