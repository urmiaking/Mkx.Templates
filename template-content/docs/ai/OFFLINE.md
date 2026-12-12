# Offline-capable PWA — agent implementation guide

## Default contract

This template is an online-first, offline-readable application, not an offline transaction system. The real Blazor WebAssembly router, layout and pages remain the UI during a disconnect. No separate offline dashboard. Online requests always use the server first. Previously authorized, opted-in GET responses can be used on transport failures or HTTP 5xx; 401/403/404 and unmarked successful responses do not silently return stale data. No fabricated empty collections or successful writes, no queued POST/PUT/PATCH/DELETE, and no automatic replay or conflict resolution. A missing or expired cache entry follows the normal error/retry UI. The server remains the authority for authentication, authorization and mutations.

### Configuration

In the Server appsettings.json:

```json
{
  "Features": {
    "Pwa": true,
    "PwaInDevelopment": false,
    "Offline": {
      "Mode": "ReadOnly",
      "MaxAgeHours": 24,
      "MaxCacheSizeMB": 50,
      "HealthCheckIntervalSeconds": 15
    }
  }
}
```

- ReadOnly (default): real offline WASM shell, minimal last-known UI identity, explicitly approved GET cache.
- ShellOnly: real offline WASM shell but no cached authenticated identity or operational data. Authentication-dependent routes may remain unavailable offline.
- Disabled: basic PWA with the original public offline notice; no offline identity/data cache or full shell precache.
- Pwa=false disables registration/scripts. If upgrading an already installed product, disabling registration does not unregister previously installed workers automatically; use a deliberate retirement strategy.
- PwaInDevelopment=true enables the real worker in local Development; default false so normal Hot Reload development remains unchanged. Test changes with the worker active, not only normal dev mode.
- MaxAgeHours: 1–168; default 24. MaxCacheSizeMB: 4–200; default 50. HealthCheckIntervalSeconds: 5–300; default 15. These are bounded settings, not guarantees of physical disk allocation.

## Architecture and extension points

| Source | Responsibility |
|---|---|
| Server/Extensions/WebHostingExtensions.cs | Generates build-scoped worker and static asset aliases from SDK endpoint manifest. Registers offline-policy middleware after authentication/authorization. |
| Server/wwwroot/service-worker.template.js | Atomic anonymous app-shell precache, immutable asset reuse, network-first navigation, same-worker Web Push and update progress. |
| Server/Components/App.razor and App.razor.cs | Supplies mode, schema, limits, generated-name claim prefix, optional default sample URL; loads offline scripts before Blazor. |
| Client/Pages/OfflineAppShell.razor | Public non-prerendered entry document for the existing WASM router. No personalized server-rendered content. |
| Server/Offline/OfflineCacheAttribute.cs | Explicit read opt-in; response policy and opaque scope digest. |
| Server/wwwroot/js/offline-config.js | Product adapter: registered cache groups, default GET prefetches, proven narrow mutation dependencies, app namespace. |
| Server/wwwroot/js/offline-store.js | Encrypted IndexedDB, session identity, exact keys, TTL, version and budget, revision checks. |
| Server/wwwroot/js/offline-client.js | Network-first fetch adapter, fallback, invalidation, readiness, reconnect events. |
| Client/Services/ConnectivityService.cs | WASM-only reactive C# service; Unknown/Online/Offline. |
| Client/Common/PersistentAuthenticationStateProvider.cs | Distinguishes cached UI identity, refreshes verified identity on reconnect and clears unavailable/expired identity. |

The Service Worker never caches API responses or authenticated navigations in Cache Storage. The anonymous shell is requested without credentials. All SDK-published uncompressed _framework endpoints are included, not just .wasm and .js: Debug builds also request .pdb symbols and potentially source maps. Runtime-generated resource-collection modules are discovered in the shell import map; they may not appear in the SDK manifest. Fingerprinted/logical aliases share an entry; compressed variants are negotiated rather than downloaded redundantly. Unchanged immutable fingerprinted files may be reused across completed builds. Never add arbitrary URL-extension rules or cache user uploads. A failed required asset download must prevent worker activation and remove the incomplete version. Preserve the existing update helper, real file-count progress, dirty-editor guard and Web Push.

## Adding a cacheable feature — mandatory steps for agents

1. Inspect the DTO, its authorization and business sensitivity. A read may be cacheable only if retaining the complete JSON on the user's device is acceptable and stale display cannot be mistaken for authoritative state. Do not opt in accounts/security, antiforgery, permissions administration, audit/logs, confidential financial/HR data or credential-bearing responses by default. Do not infer approval from the URL prefix.
2. Opt in at the specific authenticated GET action using the Server attribute; preserve normal authorization. For example:

```csharp
[OfflineCache("Catalog", maxAgeMinutes: 120)]
[HttpGet]
[Authorize(Policy = AppPolicies.Catalog.View)]
public async Task<IActionResult> GetAll(/* existing parameters */)
    => Ok(await service.GetAllAsync(/* existing parameters */));
```

This is a schematic extension example, not a built-in Catalog module. The server emits X-Mkx-Offline-Policy only on authorized HTTP 200 JSON GETs and X-Mkx-Offline-Scope for the authenticated scope. HTTP Cache-Control remains no-store; only the explicit IndexedDB adapter retains opted-in data. ExcludeWhenQueryTrue can opt out of administrative variants of a read, but never replaces authorization.
3. Register the exact group in offline-config.js. An unregistered policy is ignored. If automatic initial preparation is useful, add only a bounded set of default list URLs using the same parameter names, order and values as the real Client URL builder. Do not warm all pages, arbitrary searches, private details or large data sets. Normal successful reads are cached automatically, even without prefetch. Never make the user click a separate enable-cache button.
4. Keep the default global invalidation for unknown or cross-domain mutations. A narrower mutationGroups(method,path) rule may return an explicit list only after proving all affected read groups. [] means no business records change (for example device push registration). null means all groups. Revisions are checked before and after attempted mutations, including failures with uncertain outcome, and prevent late reads from restoring invalidated entries in other tabs. Re-fetch relevant lists after successful mutations. Add positive and negative tests for every narrow dependency rule.
5. Preserve server-side authorization, normal client error/loading states and exact DTO semantics. Never replace uncached results with empty data. Do not use the cached principal to grant server permissions or allow offline writes.
6. Use IConnectivityService in WASM components when a flow needs it; subscribe/unsubscribe to ConnectivityChanged and use InvokeAsync for UI updates. IsOnline is a connectivity hint, not proof that a mutation succeeded. Keep SSR account flows independent of this service. The existing avatar dot is green/red (neutral before readiness is known); no global banner or separate offline screen. For data-specific decisions, clearly indicate stale or unavailable values where material.
7. Test the feature and update this guide or the product adapter documentation. Do not copy another product's cache paths, claim prefix, groups or invalidation graph.

## Reference feature and generated products

The optional SampleItem list/detail actions demonstrate [OfflineCache("SampleItems")]. The adapter registers the group and automatically prepares the default first-page URL only when the sample is compiled in. App.razor.cs constructs the URL with ApiUrls and RequestFilter so cache keys match real requests. The minimal generation (--IncludeSample false) has no sample prefetch/group; it still has the full shell, auth UI and connectivity infrastructure. When replacing the sample, remove its adapter registration and prefetch along with the sample module and define the real product policies.

Template generation replaces Mkx.Templates in application IDs, cache prefixes, namespaces and file paths. The claim prefix is computed from nameof(Mkx.Templates) in Razor because multi-part generated names use their final segment in AppPolicies. Do not hardcode the original template prefix or a prior product name. Preserve the same-origin base-path assumptions or explicitly redesign and test them if introducing subpath hosting.

## Identity, storage and consistency limits

The store binds AES-GCM records to session and principal scope with versioned authenticated metadata. It preserves exact query semantics, expires entries, enforces an approximate global logical 50 MiB/250-record budget and a 2 MiB per-response cap, and evicts obsolete data using a separate metadata store. Keys live in sessionStorage and generations/revisions in localStorage; browser storage can be evicted, blocked or removed and is not a database backup. A reload of the previously prepared session can restore cached UI identity; a cold new tab or session may not have a key. No passwords, tokens or security stamps are stored as claims. Logout/confirmed anonymous identity, principal changes, expiry and incompatible build versions invalidate access. A scope mismatch rejects the response and initiates revalidation. A hydrated Blazor principal is not proof that the fetch adapter has established its identity gate: the WASM provider always performs the auth-state handshake, and the adapter lazily serializes one network-first identity check before the first read of an existing session if a custom/hydrated provider skipped it. Never bypass the gate just because sessionStorage contains a key. A browser/device with compromised same-origin code or XSS can access session data and keys; this is not a defense against that. Remote permission changes and writes by other users cannot be observed while disconnected. Data is not a transactional replica. Never market this as offline CRUD.

## Acceptance and troubleshooting

Run the configured Development server with Features__Pwa=true and Features__PwaInDevelopment=true. Open the authenticated app online, allow the worker to finish installing and control the page, then prepare/read approved data. In Chrome DevTools use Network > Offline and normal reload (not hard reload or bypass Service Worker). Verify the actual application UI, red avatar and cached list/detail; missing queries should show normal error states, and writes must not appear successful. Reconnect: verify green avatar, current principal and fresh server data. Also test server 5xx/outage separately, logout/cross-tab revocation, changed claims, expiration, concurrent reads and version updates while editing. If loading stops at 98–100%, inspect all _framework boot requests, PDB aliases in Debug and dynamic resource-collection imports. Do not hide the splash or activate a partial worker as a workaround.

Run Tests/browser/offline-store.test.mjs, pwa.test.mjs and push.test.mjs, plus OfflinePolicyTests and AuthStateTests. The existing verify.ps1 runs the full regression suite. At the template repository level, scripts/verify-template.ps1 additionally packs, installs in an isolated hive and verifies Acme.Starter and Acme.Minimal; generated-name scope and sample omission are covered. VM/HTTP tests do not prove authenticated real-browser offline reload, production rollout or physical-device performance; record actual browser evidence and any unavailable checks.

## Update lifecycle and safe form acknowledgement

The PWA helper starts registration at DOMContentLoaded (or immediately if already ready), once per document. A controlled foreground page reconciles installing/waiting/active state once per second and on visibilitychange, pageshow and online; on resume it requests the installing worker's most recent real file-count progress. Background/frozen pages may jump straight to 100% when they resume; do not invent intermediate percentages or interpret 100% as activation. First install is silent.

Activation/reload and every manual recovery action honor dirty/busy forms, open dialogs, the startup splash and document visibility. An installed waiting worker receives at most three automatic activation attempts, spaced at least five seconds apart. If it stays waiting, expose the safe Apply update action; if activation is taking longer than 15 seconds, expose recovery/status feedback. Manual reload is allowed only after the browser confirms the new worker is activated (controller takeover or the matching registration.active worker). Never reload a partially installed or activating worker, force skipWaiting on install, or remove dirty guards to hide an update stall.

A native form that remains mounted after saving must render data-pwa-save-revision with a stable revision (e.g. a counter). Increment it only after confirmed successful persistence or an explicit confirmed discard/reset that restores the clean model, never on submit, validation failure, timeout or offline mutation. Each input/change records the current revision; a changed revision releases only that old dirty marker, and subsequent edits remain protected. Keep aria-busy="true" during asynchronous saving, and retain existing data-unsaved="true" and dialog guards. Forms without an acknowledgement stay protected until detached. Do not use a timer, synthetic submit or clearing every form to bypass this contract.
