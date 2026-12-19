# Database & Persistence Guide

EF Core belongs in Infrastructure. Domain has no EF context/configuration; SDK Domain intentionally contains Identity models that Core Domain may reference. Shared has no server persistence dependencies and Client never accesses DbContext.

Use `IEntityTypeConfiguration<T>` and explicitly configure keys, strong-ID conversions, required/optional columns, string lengths, decimal precision, relationships/FKs, indexes/uniqueness and delete behavior where integrity depends on them.

Reusable filtering/includes/order/paging/single-result intent belongs in specifications. Avoid duplicated predicates across services. Use no-tracking reads when supported and mutation is unnecessary.

Do not create feature repositories merely to rename generic CRUD. Add repository behavior only when existing repository/specification APIs cannot express it cleanly. Use established transaction boundaries for atomic use cases.

For migrations use `TOOLS.md`; inspect Up/Down, destructive operations, nullability, FK/delete behavior, indexes and precision. Do not rewrite deployed migration history as normal development.

The .NET 10 template starts with a single `Initial` migration and a matching EF Core 10 snapshot. Both generated variants create the required Identity, passkey, data protection, push subscription and audit tables. Only the variant generated with the sample creates the `Tests` table. Keep the `IncludeSample` guards in the migration and snapshot aligned when refreshing the template baseline.

The regenerated baseline targets empty databases. Existing installations with older migration IDs need an explicit upgrade plan that reconciles the schema and preserves their data before deploying this release. A disposable local database can be dropped and rebuilt from the baseline. Verify the SQL server and database name before dropping it.

Seeders use `IDbSeeder`, must be idempotent, and should not inject transient test data into production startup.

Use DB constraints/indexes for concurrency-critical invariants, consider optimistic concurrency for concurrent editing, page large results, avoid N+1 patterns and index actual query/filter/sort paths.
