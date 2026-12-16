namespace Mkx.Tools;

internal sealed partial class ScaffoldRender
{
    private void RenderService()
    {
        Add("service", "application", $"Mappers/{ent}Mapper.cs", $$"""
            using Mapster;
            using {{Aggregate}};
            using {{Dtos}};

            namespace {{app}}.Mappers;

            internal sealed class {{ent}}Mapper : IRegister
            {
                public void Register(TypeAdapterConfig config)
                {
                    config.NewConfig<{{ent}}, {{Dto}}>()
                        .Map(d => d.Id, x => x.Id.Value){{(s.Concurrency ? "\n            .Map(d => d.Version, x => x.Version)" : "")}}
            {{JoinLines(fields.Select(f => $"            .Map(d => d.{f.Name}, x => {f.FromDomain("x." + f.Name)})"))}};
                }
            }
            """);
        foreach (var operation in new[] { "Create", "Update" }.Where(x => s.Actions.Contains(x.ToLowerInvariant())))
        {
            var request = operation + ent + "Request";
            var rules = JoinLines(fields.SelectMany(f => f.FailConditions("value").Select(r =>
                $"        RuleFor(x => x.{f.Name}).Must(value => !({r.Expression})).WithMessage({Literal(r.Message)});")));
            Add("service", "application", $"Validators/{collection}/{request}Validator.cs", $$"""
                using FluentValidation;
                using {{Dtos}};
                using {{sdkShared}}.Attributes;

                namespace {{app}}.Validators.{{collection}};

                [ScopedService]
                public sealed class {{request}}Validator : AbstractValidator<{{request}}>
                {
                    public {{request}}Validator()
                    {
                {{rules}}
                    }
                }
                """);
        }
        var validators = (s.Create ? $", Create{ent}RequestValidator createValidator" : "") + (s.Update ? $", Update{ent}RequestValidator updateValidator" : "");
        var lib = s.Edit ? $"using {app}.Validators.{collection};" : "";
        var specs = s.HasView || s.Update || s.Delete ? $"using {infra}.Specifications.{collection};" : "";
        var body = new List<string>();
        if (s.List) body.Add($$"""
                public async Task<PagedList<{{Dto}}>> GetAllAsync(RequestFilter filter{{(Browse ? $", {ent}Browse? browse = null" : "")}}, CancellationToken cancellationToken = default)
                {
                    filter = filter.Normalize();
                    var total = await repository.CountAsync(new {{collection}}FilterSpecification(filter{{FilterCtor}}, paginate: false), cancellationToken);
                    var list = await repository.ListAsync(new {{collection}}FilterSpecification(filter{{FilterCtor}}), cancellationToken);
                    return new() { Data = mapper.Map<List<{{Dto}}>>(list), Total = total, Skip = filter.Skip!.Value, Take = filter.Take!.Value };
                }
            """);
        if (s.Get) body.Add($$"""
                public async Task<{{Dto}}> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
                    mapper.Map<{{Dto}}>(await FindAsync(id, false, cancellationToken));
            """);
        if (s.Create) body.Add($$"""
                public async Task<{{Dto}}> CreateAsync(Create{{ent}}Request request, CancellationToken cancellationToken = default)
                {
                    await createValidator.ValidateAndThrowAsync(request, cancellationToken);
            {{RenderReferenceCheck(update: false)}}
                    var entry = {{ent}}.Create({{RequestProperties}});
                    await repository.CreateAsync(entry, cancellationToken);
                    return mapper.Map<{{Dto}}>(entry);
                }
            """);
        if (s.Update) body.Add($$"""
                public async Task<{{Dto}}> UpdateAsync(Guid id, Update{{ent}}Request request, CancellationToken cancellationToken = default)
                {
                    await updateValidator.ValidateAndThrowAsync(request, cancellationToken);
                    var entry = await FindAsync(id, true, cancellationToken);
            {{(s.Concurrency ? "        CheckVersion(entry, request.Version);" : "")}}
            {{RenderReferenceCheck(update: true)}}
                    entry.Update({{RequestProperties}});
                    await repository.SaveAsync(cancellationToken);
                    return mapper.Map<{{Dto}}>(entry);
                }
            """);
        if (s.Delete) body.Add($$"""
                public async Task DeleteAsync(Guid id{{VersionParameter}}, CancellationToken cancellationToken = default)
                {
                    var entry = await FindAsync(id, true, cancellationToken);
            {{(s.Concurrency ? "        CheckVersion(entry, version);" : "")}}
                    await repository.DeleteAsync(entry, cancellationToken);
                }
            """);
        if (s.Get || s.Update || s.Delete) body.Add($$"""
                private async Task<{{ent}}> FindAsync(Guid id, bool tracking, CancellationToken cancellationToken) =>
                    await repository.SingleOrDefaultAsync(new {{ent}}ById(new {{ent}}Id(id), tracking), cancellationToken)
                        ?? throw new NotFoundException("Record not found.");
            """);
        if (s.Concurrency && (s.Update || s.Delete)) body.Add($$"""
                private static void CheckVersion({{ent}} item, Guid version)
                {
                    if (version == Guid.Empty) throw new ArgumentException("A version is required.", nameof(version));
                    if (version != item.Version) throw new DbUpdateConcurrencyException();
                }
            """);
        Add("service", "application", $"Services/{ent}Service.cs", $$"""
            using FluentValidation;
            using MapsterMapper;
            using Microsoft.EntityFrameworkCore;
            using {{Aggregate}};
            using {{infra}}.Repositories.Abstractions;
            {{specs}}
            {{lib}}
            using {{sdkServerShared}}.Data;
            using {{sdkServerShared}}.Exceptions;
            using {{sdkShared}}.Attributes;
            using {{shared}}.Abstractions;
            using {{Dtos}};

            namespace {{app}}.Services;

            [ScopedService]
            internal sealed class {{ent}}Service({{Repo}} repository{{(s.Actions.SetEquals(["delete"]) ? "" : ", IMapper mapper")}}{{validators}}) : {{Contract}}
            {
            {{string.Join("\n\n", body)}}
            }
            """);
    }

    private string RenderReferenceCheck(bool update)
    {
        return JoinLines(fields.Where(f => f.Key is not null).Select(f =>
        {
            var source = "request." + f.Name;
            var sameId = update && f.Raw.Reference!.Entity == ent ? f.Param + " == id || " : "";
            var validation = $"({sameId}!await repository.{f.Name}ExistsAsync({f.Param}, cancellationToken))";
            return $$"""
                        if ({{source}} is Guid {{f.Param}} && {{validation}})
                            throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(request.{{f.Name}}), "رکورد مرتبط معتبر نیست.")]);
                """;
        }));
    }

    private string RenderApi()
    {
        var operations = new List<string>();
        if (s.List) operations.Add($$"""
                [HttpGet]
                public async Task<IActionResult> List([FromQuery] RequestFilter filter{{(Browse ? $", [FromQuery] {ent}Browse? browse" : "")}}, CancellationToken cancellationToken) =>
                    Ok(await service.GetAllAsync(filter{{BrowseArgument}}, cancellationToken));
            """);
        if (s.Get) operations.Add($$"""
                [HttpGet({{Routes}}.ById)]
                public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) => Ok(await service.GetAsync(id, cancellationToken));
            """);
        if (s.Create) operations.Add($$"""
                [HttpPost]
                [Authorize(Policy = {{s.ManagePolicy}})]
                public async Task<IActionResult> Create(Create{{ent}}Request request, CancellationToken cancellationToken)
                {
                    var created = await service.CreateAsync(request, cancellationToken);
                    return {{(s.Get ? $"Created({Routes}.Item(created.Id), created)" : "StatusCode(201, created)")}};
                }
            """);
        if (s.Update) operations.Add($$"""
                [HttpPut({{Routes}}.ById)]
                [Authorize(Policy = {{s.ManagePolicy}})]
                public async Task<IActionResult> Update(Guid id, Update{{ent}}Request request, CancellationToken cancellationToken) =>
                    Ok(await service.UpdateAsync(id, request, cancellationToken));
            """);
        if (s.Delete) operations.Add($$"""
                [HttpDelete({{Routes}}.ById)]
                [Authorize(Policy = {{s.ManagePolicy}})]
                public async Task<IActionResult> Delete(Guid id{{(s.Concurrency ? ", [FromQuery] Guid version" : "")}}, CancellationToken cancellationToken)
                {
                    await service.DeleteAsync(id{{VersionArgument}}, cancellationToken);
                    return NoContent();
                }
            """);
        return $$"""
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Mvc;
            using {{sdkApi}};
            using {{sdkServerShared}}.Data;
            using {{shared}}.Abstractions;
            using {{shared}}.Authorization;
            using {{shared}}.Routes;
            using {{Dtos}};

            namespace {{server}}.Controllers;

            [Route({{Routes}}.Api)]
            [Authorize(Policy = {{s.ViewPolicy}})]
            public sealed class {{collection}}Controller({{Contract}} service) : ApiControllerBase
            {
            {{string.Join("\n\n", operations)}}
            }
            """;
    }

    private string RenderClient()
    {
        var methods = new List<string>();
        if (s.List) methods.Add($$"""
                public async Task<PagedList<{{Dto}}>> GetAllAsync(RequestFilter filter{{(Browse ? $", {ent}Browse? browse = null" : "")}}, CancellationToken cancellationToken = default)
                {
                    using var response = await http.GetAsync({{Routes}}.List(filter{{BrowseArgument}}), cancellationToken);
                    return await ReadAsync<PagedList<{{Dto}}>>(response, cancellationToken);
                }
            """);
        if (s.Get) methods.Add($$"""
                public async Task<{{Dto}}> GetAsync(Guid id, CancellationToken cancellationToken = default)
                {
                    using var response = await http.GetAsync({{Routes}}.Item(id), cancellationToken);
                    return await ReadAsync<{{Dto}}>(response, cancellationToken);
                }
            """);
        if (s.Create) methods.Add($$"""
                public async Task<{{Dto}}> CreateAsync(Create{{ent}}Request request, CancellationToken cancellationToken = default)
                {
                    using var response = await http.PostAsJsonAsync({{Routes}}.Api, request, json, cancellationToken);
                    return await ReadAsync<{{Dto}}>(response, cancellationToken);
                }
            """);
        if (s.Update) methods.Add($$"""
                public async Task<{{Dto}}> UpdateAsync(Guid id, Update{{ent}}Request request, CancellationToken cancellationToken = default)
                {
                    using var response = await http.PutAsJsonAsync({{Routes}}.Item(id), request, json, cancellationToken);
                    return await ReadAsync<{{Dto}}>(response, cancellationToken);
                }
            """);
        if (s.Delete) methods.Add($$"""
                public async Task DeleteAsync(Guid id{{VersionParameter}}, CancellationToken cancellationToken = default)
                {
                    using var response = await http.DeleteAsync({{Routes}}.{{(s.Concurrency ? "Delete(id, version)" : "Item(id)")}}, cancellationToken);
                    if (!response.IsSuccessStatusCode) throw await HttpRequestFailedException.GetExceptionAsync(response, cancellationToken);
                }
            """);
        if (!s.Actions.SetEquals(["delete"])) methods.Add("""
                private async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken token)
                {
                    if (!response.IsSuccessStatusCode) throw await HttpRequestFailedException.GetExceptionAsync(response, token);
                    return await response.Content.ReadFromJsonAsync<T>(json, token) ?? throw new UnexpectedHttpResponseException();
                }
            """);
        return $$"""
            using System.Net.Http.Json;
            using System.Text.Json;
            using {{sdkServerShared}}.Data;
            using {{sdkServerShared}}.Exceptions;
            using {{sdkShared}}.Attributes;
            using {{sdkShared}}.Exceptions;
            using {{shared}}.Abstractions;
            using {{shared}}.Routes;
            using {{Dtos}};

            namespace {{client}}.Services;

            [ScopedService]
            public sealed class {{ent}}ClientService(HttpClient http{{(s.Actions.SetEquals(["delete"]) ? "" : ", JsonSerializerOptions json")}}) : {{Contract}}
            {
            {{string.Join("\n\n", methods)}}
            }
            """;
    }

    private string RenderTests()
    {
        var positive = Join(fields.Select(f => f.TestValue()));
        var negativeIndex = fields.ToList().FindIndex(f => f.Raw is { Type: "string", Required: true });
        var negative = negativeIndex < 0 ? "" : $$"""

                [Fact]
                public void InvalidRequiredTextIsRejected() =>
                    Assert.Throws<ArgumentException>(() => {{Aggregate}}.{{ent}}.Create({{Join(fields.Select((f, i) => i == negativeIndex ? "\" \"" : f.TestValue()))}}));
            """;
        var auth = "";
        var crud = "";
        if (s.List)
        {
            var listUrl = Routes + ".Api";
            auth = $$"""

                    [Fact]
                    public async Task ListingRequiresTheRegisteredCapability()
                    {
                        var ct = TestContext.Current.CancellationToken;
                        using var host = new TestHost();
                        using var anonymous = host.Client();
                        using var wrong = host.Client({{(s.ViewPolicy == "AppPolicies.Users.View" ? "AppPolicies.AuditTrail.View" : "AppPolicies.Users.View")}});
                        using var allowed = host.Client({{s.ViewPolicy}});
                        using var anon = await anonymous.GetAsync({{listUrl}}, ct);
                        using var forbidden = await wrong.GetAsync({{listUrl}}, ct);
                        using var success = await allowed.GetAsync({{listUrl}}, ct);
                        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
                        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
                        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
                    }
                """;
        }
        if (s.Create && fields.All(f => f.Raw.Type != "reference" || !f.Raw.Required))
        {
            var ifGet = s.Get ? $$"""

                            var read = await manager.GetFromJsonAsync<{{Dto}}>({{Routes}}.Item(item.Id), ct);
                            Assert.Equal(item.Id, read!.Id);
                """ : "";
            var ifUpdate = s.Update ? $$"""

                            var update = new Update{{ent}}Request({{Join(fields.Select(f => f.TestValue(1)))}}{{(s.Concurrency ? ", item.Version" : "")}});
                            using var updated = await manager.PutAsJsonAsync({{Routes}}.Item(item.Id), update, ct);
                            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
                            item = (await updated.Content.ReadFromJsonAsync<{{Dto}}>(cancellationToken: ct))!;
                {{(s.Concurrency ? $"            using var stale = await manager.PutAsJsonAsync({Routes}.Item(item.Id), update, ct);\n            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);" : "")}}
                """ : "";
            var ifDelete = s.Delete ? $$"""

                            using var deleted = await manager.DeleteAsync({{Routes}}.{{(s.Concurrency ? "Delete(item.Id, item.Version)" : "Item(item.Id)")}}, ct);
                            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
                {{(s.Get ? $"            using var missing = await manager.GetAsync({Routes}.Item(item.Id), ct);\n            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);" : "")}}
                """ : "";
            var deniedWrite = s.ViewPolicy != s.ManagePolicy ? $$"""

                        using var viewOnly = host.Client({{s.ViewPolicy}});
                        await CsrfAsync(viewOnly, ct);
                        using var denied = await viewOnly.PostAsJsonAsync({{Routes}}.Api, request, ct);
                        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
                """ : "";
            crud = $$"""

                    [Fact]
                    public async Task ConfiguredWriteOperationsRespectPermissionAndPersist()
                    {
                        var ct = TestContext.Current.CancellationToken;
                        using var host = new TestHost();
                        using var manager = host.Client({{s.ViewPolicy}}, {{s.ManagePolicy}});
                        var request = new Create{{ent}}Request({{positive}});{{deniedWrite}}
                        using var withoutToken = await manager.PostAsJsonAsync({{Routes}}.Api, request, ct);
                        Assert.Equal(HttpStatusCode.BadRequest, withoutToken.StatusCode);
                        await CsrfAsync(manager, ct);
                        using var created = await manager.PostAsJsonAsync({{Routes}}.Api, request, ct);
                        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync(ct));
                        var item = (await created.Content.ReadFromJsonAsync<{{Dto}}>(cancellationToken: ct))!;
                        Assert.NotEqual(Guid.Empty, item.Id);{{ifGet}}{{ifUpdate}}{{ifDelete}}
                    }

                    private sealed record CsrfResponse(string RequestToken);

                    private static async Task CsrfAsync(HttpClient client, CancellationToken ct)
                    {
                        var csrf = await client.GetFromJsonAsync<CsrfResponse>(ApiUrls.Accounts.Antiforgery(), ct);
                        Assert.NotNull(csrf);
                        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
                        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf.RequestToken);
                    }
                """;
        }
        return $$"""
            using System.Net;
            using System.Net.Http.Json;
            using {{shared}}.Authorization;
            using {{shared}}.Routes;
            using {{Dtos}};

            namespace {{tests}};

            public sealed class {{TestName}}
            {
                [Fact]
                public void AggregateUsesStrongVersionSevenIdentity()
                {
                    var entity = {{Aggregate}}.{{ent}}.Create({{positive}});
                    Assert.NotEqual(Guid.Empty, entity.Id.Value);
                    Assert.Equal(7, entity.Id.Value.Version);
                }
            {{negative}}{{auth}}{{crud}}
            }
            """;
    }
}
