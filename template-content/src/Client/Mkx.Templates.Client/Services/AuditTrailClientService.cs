using System.Net.Http.Json;
using System.Text.Json;
using Mkx.Templates.Sdk.Server.Shared.Data;
using Mkx.Templates.Sdk.Server.Shared.Exceptions;
using Mkx.Templates.Sdk.Shared.Attributes;
using Mkx.Templates.Sdk.Shared.Exceptions;
using Mkx.Templates.Shared.Abstractions;
using Mkx.Templates.Shared.DTOs.Auditing;
using Mkx.Templates.Shared.Routes;

namespace Mkx.Templates.Client.Services;

[ScopedService]
public sealed class AuditTrailClientService(HttpClient client, JsonSerializerOptions jsonOptions) : IAuditTrailService
{
    public Task<PagedList<AuditSummary>> GetAllAsync(AuditFilter filter, CancellationToken cancellationToken = default)
        => ReadAsync<PagedList<AuditSummary>>(ApiUrls.AuditTrail.List(filter), cancellationToken);

    public Task<AuditWindow> GetWindowAsync(AuditFilter filter, CancellationToken cancellationToken = default)
        => ReadAsync<AuditWindow>(ApiUrls.AuditTrail.Window(filter), cancellationToken);

    public Task<AuditDetail> GetAsync(Guid id, CancellationToken cancellationToken = default)
        => ReadAsync<AuditDetail>(ApiUrls.AuditTrail.Get(id), cancellationToken);

    private async Task<T> ReadAsync<T>(string url, CancellationToken token)
    {
        using var response = await client.GetAsync(url, token);
        if (!response.IsSuccessStatusCode) throw await HttpRequestFailedException.GetExceptionAsync(response, token);
        return await response.Content.ReadFromJsonAsync<T>(jsonOptions, token) ?? throw new UnexpectedHttpResponseException();
    }
}
