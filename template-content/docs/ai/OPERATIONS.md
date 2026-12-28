# Operations and optional integrations

## Configuration defaults

| Key | Default/contract |
|---|---|
| ConnectionStrings:Mkx.Templates | Base appsettings has local Windows integrated SQL without a password; template generation replaces both key/database with the project name; override for your deployment |
| Database:ApplyMigrationsOnStartup | false in production; true in Development |
| Database:SeedOnStartup | false in production; true in Development |
| BootstrapAdmin:Enabled | false; when enabled requires Username/Password secrets |
| Features:Pwa | true; updates activate automatically when the current page is safe to reload |
| Features:PwaInDevelopment | false; opt in for realistic offline testing |
| Features:Offline | ReadOnly; 24 h / 50 MiB / 15 s; explicit GET policies only; see [OFFLINE.md](OFFLINE.md) |
| Logging:UseSqlStore | true. Enables the SQL sink and event retrieval on the administrator log page |
| ReverseProxy:KnownProxies | explicit trusted IPs; keep framework loopback defaults, never trust arbitrary forwarded addresses |
| Sms:Endpoint | empty; SMS workflows fail rather than pretend to send |
| Sms:ApiKey | optional secret sent as X-API-Key |

All SQL consumers (EF, optional SQL logs/UI and Rebus) use the project-named connection key. There is no fallback to `Default`, which could silently select unrelated shared configuration. Base appsettings supplies a password-free local SQL example even when the environment is Production; deployment configuration should override it. User-secrets load automatically in Development. Database isolation depends on the database name/SQL server, while secret isolation depends on the generated UserSecretsId; the configuration key alone is not a global isolation boundary.

No CORS is needed for this same-origin template. If adding a separate frontend, define explicit origins, cookie/CSRF strategy and tests rather than permissive wildcard credentialed CORS. Use TLS at the edge and configure proxy trust before relying on client IP rate limiting. The host adds nosniff, referrer and permissions headers, HSTS outside Development and no-store on API responses. A strict CSP is product/deployment specific because Blazor/WebAssembly and import maps have script/style requirements.

Auth/verification mutations (including `POST /api/user-accounts/passkeys/request-options`) are limited to 20 per minute per client IP; other mutations to 100. Safe reads are unthrottled. Rejections return 429 and Retry-After. These in-process limits and SMS cooldowns are single-instance defaults; multiple replicas require a shared limiter/cooldown mechanism. Never log request bodies, passwords, OTPs, passkey challenges or provider API keys.

`/health/live` does not query storage; `/health/ready` checks SQL connectivity and pending migrations. Keep readiness available to your orchestrator; do not expose sensitive diagnostic payloads. Apply reviewed SQL scripts/bundles with deployment permissions before replicas start. Runtime credentials should not have schema-altering permissions.

MapStaticAssets owns the fingerprinted/compressed public asset endpoints and cache headers. Do not add a global static-cache middleware: successful dynamic HTML, account responses and health checks must not inherit public asset caching.

Responses that issue antiforgery tokens use both `no-cache` and `no-store`. Keep both directives when setting a cache header before token generation so ASP.NET Core can preserve it.

## PWA update feedback
The installing worker reports completed precache files after each successful Cache Storage write. The existing controlled page displays an indeterminate progress bar until counts arrive, then a determinate file-count percentage (not bytes or time). Installation failures leave the active version intact and remove the incomplete new cache. A completed update waits for the existing dirty-form/dialog guard, then activates and reloads once. First installation is silent. The page reconciles the controller and installing/waiting worker state locally every second while an update is pending (without additional update network requests), in addition to lifecycle events. Completed file transfers show preparation until installation completes; late progress cannot overwrite activation or first-claim completion. Foreground resume requests current progress, activation retries are bounded (three attempts, five seconds apart), and safe manual recovery never bypasses the dirty guard. Persistent native forms acknowledge successful saves with data-pwa-save-revision; see OFFLINE.md for the required contract. Enhanced navigation retains a single update lifecycle per document. Counts cover the anonymous shell and complete SDK/runtime-import resource set. Only manifest-approved public resources and the anonymous shell enter Cache Storage. Operational GET data uses separately encrypted, policy-scoped IndexedDB. See [OFFLINE.md](OFFLINE.md).

## SMS adapter

SmsSender is a typed HttpClient with a 15-second timeout. Configure an HTTPS webhook receiving JSON `{ phoneNumber, message }`, optionally authenticated with X-API-Key. A 2xx means accepted, not delivered; non-2xx is a failure. Configure your provider adapter when its contract differs. No automatic retry is applied to sends because retries can duplicate messages; add idempotency/delivery status using the chosen provider's contract. Replace ISmsSender in DI rather than duplicating scanning registrations.

## Observability and business audit

The administrator log page at `/logs` reads the standard Serilog SQL Server columns from `dbo.Logs` in the project database. It supports literal search across message, exception, source and event ID, severity counts for the current search and time window, and newest-first virtual scrolling. SignalR sends a change notification after each successful SQL batch. The sink buffers events for up to 250 ms before starting a write under normal load. Reconnected browsers catch up through the API. Live notifications cover writes performed by application instances using this sink. Configure a shared SignalR backplane when multiple replicas write to the same log table. Event details show the diagnostic message, stack trace, message template and XML properties when present. The page labels timestamps as server time because the default sink stores local wall-clock values. Keep the sink pointed to this table with its default timestamp and XML property options. The page offers read-only access. The database operator controls retention. Cancelled log reads are normalized to OperationCanceledException only when the request token is cancelled. Real SQL failures remain visible. Live invalidations are coalesced and wait for active list requests; a failed list requires an explicit retry or filter change to avoid self-triggered diagnostic retry loops.

ProblemDetails includes traceId/instance; ASP.NET Core supplies Activity-based request tracing and runtime meters. Console application logs are enabled; SQL storage/UI is optional. Connect your chosen OpenTelemetry/exporter outside Domain and avoid high-cardinality identity/PII metric tags. Durable business audit is distinct from diagnostics: add an append-only audit store inside the same transaction as the business mutation, with actor/action/resource/time and retention/access policy. Do not claim console logs constitute that store.

## Product-specific extension seams

NotificationPanel intentionally ships an empty list with the full-height reference presentation. Add a Shared notification contract, bounded list/read APIs, per-user persistent records, server enforcement, a single client state service and count-based badge; test cross-user access. Drag visuals, if introduced, should run in DOM pointer events/requestAnimationFrame and send one completed action to Blazor, not render on every touchmove.

Email/provider delivery, upload/storage, exports, durable jobs, tenancy and Outbox are optional product modules. Choose them only when the product requires their permissions, quotas, storage/retention and delivery semantics. Reuse the tested CRUD path and document the choice in an ADR. They are not hidden mandatory dependencies of this template.
