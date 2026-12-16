# Phase 2: application-page recipes and operations workspace

The development-only operations workspace demonstrates five related workflows: requests, organizational structure, request wizard, reports, and settings. It uses adaptive tabs, preserving draft and list state, and is a worked example rather than a second component catalog.

## What agents can reuse

- Take a finished page recipe when the workflow fits. Keep the canonical fields, cards, dialogs and lists; use a specialist input only for behavior such as bounded remote paging or a Jalali date range. Plain HTML or a small custom component is fine when it fits better.
- The [recipe map](../template-content/docs/ai/UI_PATTERNS.md) points to the entry files. Known-path work needs no discovery command. Optional context mapping includes the tabs, preview route and city endpoint.
- Browse the example at `/dev/components/patterns` in Debug under Development. Release builds omit the playground; its city endpoint provides fictional, bounded data only when the preview component is present. The preview is not production inventory or persisted settings.

## Release verification

- The full template gate verified the package and its consumer README, installed it into a separate hive, and built both the default and no-sample generated applications in Release. The three suites ran 102 .NET tests in source, 102 in the default generated app, and 90 in the minimal app. The additional adaptive UI suite ran three dependency-free browser helper tests.
- Chrome passed six integrated flows in a generated Debug application: keyboard tabs and retained list state; branch drill-down and bounded city requests; validated wizard, Jalali dates and receipt; report drill-down and print; settings failure recovery and deletion guards; and dark/reduced-motion mobile. The quantity correction regression holds the mouse button while native blur clears validation, verifies the target does not move, and checks the same action via Tab and Space. Printing used a browser stub, not a physical printer.
- The city fixture has 576 entries. Chrome initially rendered 11 rows and fetched a later window while scrolling. The API rejects requests above its server maximum.

For the real-browser gate, run `node Tests/browser/ui-patterns-smoke.mjs` against a local generated Debug host and set `UI_BASE_URL`. See the [verification guide](../template-content/docs/ai/VERIFICATION.md).

## First-prompt comparison

Four independent same-model attempts received two identical prompt pairs: a request management page with combined search/status and edit/cancel, and a transfer draft with a 10,000-result synthetic destination endpoint, overlapping requests, and error/retry. Each pair compared published master `4752fd7` with the local Phase 2 snapshot. Each attempt used a separate scratch copy and saw no other result. Browser adjudication used a rubric fixed before the results: correct workflow, edge cases, mobile/RTL/dark, keyboard/accessibility, and scoped integration (two points each).

| Task | Without Phase 2 | With Phase 2 |
| --- | --- | --- |
| Request management | 10/10, 6m49s | 10/10, 5m49s |
| Large destination search with draft | 10/10, 6m32s | 10/10, 7m34s |

One false negative came from assuming the title was a table data cell. Re-running that browser check with a title selector that also accepts a row header passed in both variants without changing their submissions. The treatment reused existing search normalization and latest-request handling. Total elapsed time was effectively tied; two tasks do not establish universal quality or time savings, and no token telemetry was available. Scratch applications and fixtures are not part of the repository or template package.
