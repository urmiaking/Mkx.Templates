# Coding & Project Conventions

Before creating services, repositories, components, helpers, exceptions, DTOs, routes, policies, CSS classes, specifications, or abstractions, search for an equivalent and inspect the closest implementation. Reuse established patterns first.

## Naming
- Aggregates/entities: singular nouns; IDs: `[Entity]Id`.
- Contracts: `I[Feature]Service`; server: `[Feature]Service`; WASM: `[Feature]ClientService`.
- DTOs: `Create[Feature]Request`, `Update[Feature]Request`, `Get[Feature]Response`.
- EF: `[Entity]Configuration`; validators: `[Request]Validator`; Mapster: `[Feature]Mapper`; specs use intent-revealing names.

## NuGet dependencies
Manage exact stable package versions in `Directory.Packages.props` and keep project `PackageReference` entries versionless. Upgrade ASP.NET Core, EF Core and the local `dotnet-ef` tool together on .NET 10. Use the latest stable third-party versions compatible with the target and dependency graph. Central transitive pinning aligns SqlClient's `System.Security.Cryptography.Pkcs` and `Microsoft.Bcl.Cryptography` dependencies with the current .NET 10 patch. Audit transitive dependencies and run the solution and template verification gates after upgrades.

## Framework compatibility

Rebus.ServiceProvider 10.7.2 currently declares Microsoft.Extensions.DependencyInjection >=8 and <11. Its DI registration is used with Microsoft.Extensions.DependencyInjection 11 via explicit PackageReference in SDK Server.Application and Server.Infrastructure. NU1608 is an upstream dependency-range warning; do not suppress it. Check the Rebus compatibility test and reevaluate the override when an updated Rebus package is available.

With EF Core 11, passkey payload AppUserPasskey.Data is mapped using ComplexProperty(...).ToJson() rather than OwnsOne. The latter conflicts with Identity's complex-property mapping. Check dotnet ef migrations has-pending-model-changes before changing migrations.
## C# and Placement
Respect nullable reference types and propagate `CancellationToken` through I/O. Use `Guid.CreateVersion7()` for new Guid-backed domain IDs unless requirements dictate otherwise. Prefer immutable transport records. Do not expose aggregate setters for binding/mapping convenience.

Domain owns invariants. Infrastructure owns EF/persistence/specifications. Shared owns DTOs/contracts/routes/policies. Application owns use cases/validation/mapping. Server owns HTTP/hosting. Client owns Blazor and HTTP implementations.

Never hardcode routes when `ApiRoutes`, `ApiUrls`, or `ClientRoutes` applies. Use SDK lifetime attributes and do not duplicate auto-scanned DI registrations. Non-trivial Blazor pages use markup + code-behind, `AppComponentBase`, and `TryRequestAsync` (explicit success; legacy `SendRequestAsync` remains for compatibility). Use semantic HTML, the existing Components/UI primitives, central app.css and --ui-* theme tokens.
