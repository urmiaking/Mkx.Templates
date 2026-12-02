using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Mkx.Templates.Sdk.Server.Shared.Exceptions;
using Mkx.Templates.Sdk.Shared.Attributes;
using Mkx.Templates.Sdk.Shared.Exceptions;
using Mkx.Templates.Shared.Abstractions;
using Mkx.Templates.Shared.DTOs.Logging;
using Mkx.Templates.Shared.Routes;

namespace Mkx.Templates.Client.Services;

[ScopedService]
public sealed class SystemLogClientService(HttpClient client, JsonSerializerOptions jsonOptions) : ISystemLogService
{
    public async Task<SystemLogPage> GetAllAsync(SystemLogFilter filter, CancellationToken cancellationToken)
        => await ReadAsync<SystemLogPage>(ApiUrls.Logs.List(filter), cancellationToken)
            ?? throw new UnexpectedHttpResponseException();

    public Task<SystemLogDetail?> GetAsync(int id, CancellationToken cancellationToken)
        => ReadAsync<SystemLogDetail>(ApiUrls.Logs.Get(id), cancellationToken, allowMissing: true);

    private async Task<T?> ReadAsync<T>(string url, CancellationToken token, bool allowMissing = false) where T : class
    {
        using var response = await client.GetAsync(url, token);
        if (allowMissing && response.StatusCode == HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode) throw await HttpRequestFailedException.GetExceptionAsync(response, token);
        return await response.Content.ReadFromJsonAsync<T>(jsonOptions, token) ?? throw new UnexpectedHttpResponseException();
    }
}
