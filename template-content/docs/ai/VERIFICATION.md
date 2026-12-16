# Verification and definition of done

## Daily or release? Decide from the diff

Default to daily development. Select evidence for the changed behavior and its risks, not for every technology in a feature. This adapts Yarat's daily/release distinction; the full verification script and existing tests are unchanged.

| Change | Daily verification |
|---|---|
| Read-only or documentation | Review the affected content, links and diff. No application build/test. |
| Text, isolated CSS/assets or non-behavioral markup | Review the diff and affected visual path if available. Build only if generated Razor/C# can change. |
| Ordinary feature, bug, API, UI or test | One incremental Debug build of the affected graph, then focused tests. An affected test project build already covers its dependencies. |
| JS/browser helper | Relevant existing Node test(s); don't add unrelated .NET/browser suites. |
| Authorization, persistence, PWA or shared runtime | Explicit allow/deny, migration/model/script, offline/update or other necessary checks. Escalate to full when impact is broad or unknown; module-specific risk alone does not make every unrelated test relevant. |

Build once; use --no-build only against matching configuration and current, successfully built inputs. Use --no-restore only if restore assets are current. Re-use successful checks on unchanged inputs. Require nonzero actual tests. On failure rerun the smallest affected check after fixing it. Report unavailable checks without implying they passed.

Full Release verification is required for publication, explicitly requested full runs, and cross-cutting change when targeted evidence is insufficient. Use scripts/verify.ps1 for the generated solution; maintainers use scripts/verify-template.ps1 for the package and both generated variants. Do not precede or follow a full run with duplicate builds/tests without a reason.

## Pick the cheapest route that proves the change

- Known documentation or a known isolated path: read the diff and run the relevant native check directly. When the solution needs no build/test, do not call Mkx merely to confirm that.
- Typical mapped work: run `mkx verify --smart` once if the tool is installed. Use `--file` for an explicit, complete list of relevant existing paths; it does not inspect the rest of Git. Otherwise use the worktree (and `--base REF` when the committed range also matters). Use `--plan` only when scope, risk or a handoff needs inspection. Planning does not execute checks.
- Ambiguous, missing or moved inputs, unresolved test mapping, unavailable Git without explicit paths, or cross-cutting auth/EF/PWA/shared configuration: do not infer that a narrow check is enough. Smart escalates incomplete input knowledge to a full run and stops if it discovers an unresolved merge conflict. For work that clearly requires a full run, invoke it directly; plain `mkx verify --full` skips diff and project-graph discovery.
- For template releases use the repository package gate directly. It already verifies the source and both generated variants. For a production application use the required Release workflow and separately exercise relevant authorization, database and browser behavior. A full Debug run is not a Release run.

A plan, `review-only` or `no-changes` result is not a passing build. A failed or unmapped focused test must be fixed or escalated explicitly, not hidden by automatic repeat. Do not reuse evidence after changing its inputs or configuration. If Mkx is unavailable, follow the same policy with native tools.

Palette regressions exercise all four palettes in light/dark, contrast, circular new-snapshot reveals and suppression of competing transitions, mode/palette persistence, mouse and real browser touch-event dragging, drag-vs-click separation, saved position after reload, viewport clamping, keyboard placement, close-animation reversal, Escape/focus restoration, light dismiss, reduced motion and 320/375px sheet placement. Mobile action bounds have equal 44px targets and 8px spacing. Screenshots remain outside the template package; browser touch emulation is not a physical-device performance measurement. Mobile touch regression also disables pointer capture, drags slowly beyond the hit box, checks that the page does not scroll, and verifies a subsequent tap opens once. Visibility coverage checks hiding from the sheet, focus handoff, persistence on reload, desktop availability, text-free four-swatch navigation at 320/375px, shared selection and restoring the tab from navigation.

```powershell
dotnet build Mkx.Templates.slnx
dotnet test --solution Mkx.Templates.slnx
./scripts/verify.ps1
```

verify.ps1 builds Release, executes tests using the Microsoft.Testing.Platform runner selected by global.json, generates TRX with xUnit's built-in reporter, checks TRX executed count >0 and runs dependency-free Node tests for PWA, Web Push, OTP submission, appearance, startup progress, login CAPTCHA and the once-per-document developer console signature. Run these commands from the generated solution root; SDK test-runner selection depends on the current directory. Root packaging verification separately performs pack -> inspect -> isolated install -> generate/build/test both Acme.Starter (sample included) and Acme.Minimal (`--IncludeSample false`), rejecting leaked sample source in the minimal variant. An exit code zero with zero discovered tests is a failure. The SQL Server model/snapshot and migration-script checks run without opening a database connection; they also assert sample table inclusion/omission.

| Change | Required evidence |
|---|---|
| Business invariant | Positive/negative domain tests |
| Use case/API | Integration tests including validation, missing records and errors |
| Authorization | Anonymous 401, missing claim 403, correct policy allowed, typo/missing provider rejected |
| Contract | Full solution and generated-name build |
| EF schema | Inspected Up/Down, persistence test, no pending model changes; actual SQL deployment where available |
| UI | Navigate real flow; loading/empty/error/retry, save failure retained, duplicate submit and dirty cancel |
| Responsive/style | Fixed desktop sidebar after refresh, mobile overlay and raised center action, light/dark, keyboard, OS reduced motion and dialog scroll |
| PWA | Manifest/runtime import coverage (including Debug symbols), atomic installation, anonymous shell and real offline refresh; explicit GET policy/scope, TTL, quota, group/cross-tab invalidation, identity/reconnect and unauthorized/missing data; automatic update, single reload, first-install behavior and dirty guard |
| Deployment | Configuration, migration strategy, health and image startup when Docker is available |

The SQLite integration suite uses actual repositories/validators/mapping and MVC middleware, with a test-only authentication scheme and a separate database per factory. Test classes run serially because concurrent SQLite in-memory host creation can race during provider collation initialization; keep test isolation and deterministic CI runs. It is not proof of SQL Server migration compatibility; inspect/generate the SQL migration script too.

The optional real-browser regression suite is `Tests/browser/ui-smoke.mjs`. With Playwright available and the local development server running, set `UI_BASE_URL` and run `node Tests/browser/ui-smoke.mjs` from the solution root. `UI_PLAYWRIGHT_MODULE` can identify an existing Playwright installation; `UI_BROWSER_CHANNEL` selects a system browser and `UI_ARTIFACTS` optionally saves screenshots outside the project. It intercepts API calls with fixture data and makes no database mutations. It checks native validation, dirty cancel, failed-save retry, pagination/search, account page rendering, static SSR field names, full-height notification behavior, responsive navigation, dark mode, OTP normalization/completion/resend and reduced motion. This supplements the real database/API tests; it does not exercise hardware passkeys, live SMS/OIDC providers or target-phone performance.

The browser suite detects whether the sample is present and skips its editor/paging flow when omitted. It verifies that the page body containing the Users table participates in entry motion, Persian numeral shaping is inherited, explicit theme changes reveal a circular View Transition (including keyboard activation), appearance persists after reload, and reduced motion changes themes immediately. Run the theme checks in a browser supporting View Transitions; the dependency-free appearance suite separately covers unsupported-browser fallback, rejected snapshots and interruption.

The reverse-theme regression deliberately delays snapshot removal beyond the circle animation and asserts that the old dark snapshot remains clipped to zero. This exposes the end-of-animation flash even when the normal browser timing only shows it for one frame. The appearance unit suite also checks that the retained animation is released after snapshot removal.

Route-motion checks cover account and Users headers/bodies (including the table) at 375px portrait, 844px landscape, 768px tablet and the 960px desktop boundary. Home and SSR identity cards also enter on mobile. Reduced-motion checks separately assert that page roots, headers, bodies and identity cards disable their animations. Viewport emulation verifies behavior/layout, not real-device frame rate.

The UI suite advances the browser clock through the five-minute authentication refresh and delays its response, checking that Home retains its DOM identity and expanded guide both during and after polling. Auth-state unit tests also cover pending I/O, reordered/unchanged claims, changed capabilities, connection failures and logout. Role permissions checks cover flat list layout, aligned search/bulk actions at 1440px and 375px, compact tree rows, search, global selection, failed-save retention and successful payloads without category nodes.

PWA VM tests exercise worker/helper/store behavior; OfflinePolicyTests compare the real SDK manifest and generated shell and verify API policy opt-in. Both generated variants are tested. See [OFFLINE.md](OFFLINE.md). These tests do not substitute for real browser service-worker installation/update. Browser layout checks and real-device frame measurements have separate purposes. Do not claim mobile FPS or deployment success from compile-only checks. Record any missing environment/device/provider explicitly.

## Adaptive UI pattern checks

Changes to windowing, remote query state, or pattern JS should exercise `AdaptivePatternTests` and `Tests/browser/adaptive-ui.test.mjs`. Check both nonzero test execution and actual error/cancellation behavior. These tests are also included in the wider gate. For an application-page redesign, do one affected Debug build, run the focused dependency-free test if shared JS changed, and exercise the affected workflow in a real browser. Do not rerun package and release gates for every styling adjustment.

The optional real-browser pattern suite is `Tests/browser/ui-patterns-smoke.mjs`. Start a Debug build under Development in an isolated local context with migrations, seeding and SQL logging off if the only target is the synthetic playground. Set `UI_BASE_URL` to that local host; if needed, set `UI_PLAYWRIGHT_MODULE` and `UI_BROWSER_EXECUTABLE` to an existing test-only Playwright installation and browser. Run `node Tests/browser/ui-patterns-smoke.mjs`. Do not point sample search or edit checks at production data. Media printing is checked using a browser print stub and print media CSS, not an actual printer.

Use the suite when changing an affected pattern. A small unrelated edit does not require running it.
