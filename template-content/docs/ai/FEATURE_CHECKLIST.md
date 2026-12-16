# Feature Implementation Checklist

## Preflight
- [ ] Read `AGENTS.md` and relevant guides; search the closest existing feature.
- [ ] Identify affected layers, persistence, authorization and UI.
- [ ] For conventional new CRUD, optionally preview a scaffold. Generate only the groups that match; hand-write bespoke rules or UX. Do not regenerate customized source.

## Domain & Infrastructure
- [ ] Aggregate/entity/value objects, strong ID and domain invariants.
- [ ] Domain tests for meaningful rules.
- [ ] EF configuration including conversions, precision, relationships, indexes and delete behavior.
- [ ] Specifications/repository changes only as needed.
- [ ] Migration created and inspected for schema changes.

## Shared & Application
- [ ] Immutable DTOs and shared service contract.
- [ ] `ApiRoutes`, `ApiUrls`, `ClientRoutes` as applicable.
- [ ] Policy constants/definitions if protected.
- [ ] Application service, FluentValidation, Mapster and cancellation propagation.

## Server & Client
- [ ] Thin authorized controller using shared routes.
- [ ] Client service using `ApiUrls` and standard HTTP exception flow.
- [ ] Blazor markup + code-behind using `AppComponentBase` and `TryRequestAsync` (explicit success; legacy `SendRequestAsync` remains for compatibility).
- [ ] Loading/error/empty/responsive/theme/accessibility behavior.
- [ ] NavMenu entry only if appropriate.
- [ ] Review offline-read suitability; opt in only approved GETs, register their groups and bounded prefetches, verify mutation dependencies and stale/error UI. See [OFFLINE.md](OFFLINE.md). No offline writes.

## Verification
- [ ] Choose daily or release checks from [VERIFICATION.md](VERIFICATION.md). Use one incremental Debug build and relevant tests for ordinary work; require a full solution/package run when publishing or when risk requires it.
- [ ] Use direct checks for known paths; when useful, run optional smart verification once. Confirm nonzero tests and keep separate evidence for runtime/migrations.
- [ ] Verify migration/runtime UI/auth paths when applicable.
- [ ] Search for duplicate DI/hardcoded routes.
- [ ] Update durable documentation when behavior/conventions changed.
