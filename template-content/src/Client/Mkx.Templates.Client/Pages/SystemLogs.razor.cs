using System.Globalization;
using Mkx.Templates.Client.Components.UI;
using System.Text.Json;
using Microsoft.JSInterop;
using Microsoft.AspNetCore.Components.Web.Virtualization;
using Mkx.Templates.Sdk.Server.Shared.Exceptions;
using Mkx.Templates.Sdk.Shared.Exceptions;
using Mkx.Templates.Shared.Abstractions;
using Mkx.Templates.Shared.DTOs.Logging;

namespace Mkx.Templates.Client.Pages;

public partial class SystemLogs
{
    private const int DefaultHours = 24;
    private static readonly CultureInfo PersianCulture = CultureInfo.GetCultureInfo("fa-IR");
    private static readonly JsonSerializerOptions CopyOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly (string Key, string Label, string Tone)[] Levels =
    [
        ("", "همه", "log-all"),
        ("Fatal", "بحرانی", "log-fatal"),
        ("Error", "خطا", "log-error"),
        ("Warning", "هشدار", "log-warning"),
        ("Information", "اطلاعات", "log-info"),
        ("Debug", "اشکال‌زدایی", "log-debug"),
        ("Verbose", "ردیابی", "log-verbose")
    ];

    private Virtualize<SystemLogSummary>? _virtualList;
    private IReadOnlyList<SystemLogLevelCount>? _levels;
    private bool? _storeEnabled;
    private bool _listLoaded, _listError;
    private SystemLogSummary? _selected;
    private SystemLogDetail? _detail;
    private CancellationTokenSource? _detailRequest;
    private string? _search, _detailError, _copyStatus;
    private string _level = "";
    private int _hours = DefaultHours;
    private int _filterRevision, _total;
    private bool _detailLoading;
    private bool HasFilters => !string.IsNullOrWhiteSpace(_search) || _level.Length > 0 || _hours != DefaultHours;
    private string PeriodLabel => _hours switch
    {
        1 => "۱ ساعت اخیر",
        168 => "۷ روز اخیر",
        720 => "۳۰ روز اخیر",
        0 => "همهٔ زمان‌ها",
        _ => "۲۴ ساعت اخیر"
    };

    private int _activeListLoads;

    private async ValueTask<ItemsProviderResult<SystemLogSummary>> LoadAsync(ItemsProviderRequest request)
    {
        _activeListLoads++;
        try { return await LoadWindowAsync(request); }
        finally { _activeListLoads--; }
    }

    private async ValueTask<ItemsProviderResult<SystemLogSummary>> LoadWindowAsync(ItemsProviderRequest request)
    {
        var revision = _filterRevision;
        var token = request.CancellationToken;
        var filter = new SystemLogFilter(request.StartIndex, Math.Clamp(request.Count, 1, 100), _search, _level, _hours);
        SystemLogPage? page;
        try
        {
            page = await LogService.GetAllAsync(filter, token);
        }
        catch (Exception ex) when (ex is HttpRequestException or HttpRequestFailedException or JsonException
            or UnexpectedHttpResponseException or OperationCanceledException)
        {
            page = null;
        }
        if (token.IsCancellationRequested || IsDisposed || revision != _filterRevision) return new([], 0);

        _listLoaded = true;
        _listError = page is null;
        if (page is not null)
        {
            _storeEnabled = page.Enabled;
            _levels = page.Levels;
        }
        _total = page is null ? 0 : CountFor(page.Levels, filter.Level);
        await InvokeAsync(StateHasChanged);
        return new(page?.Entries.Take(request.Count) ?? [], _total);
    }

    private static int CountFor(IReadOnlyList<SystemLogLevelCount> levels, string? level) => levels
        .Where(item => string.IsNullOrEmpty(level) || string.Equals(item.Level, level, StringComparison.OrdinalIgnoreCase))
        .Sum(item => item.Count);

    private static readonly ActivityOverview.Option[] OverviewOptions = Levels.Select(level =>
        new ActivityOverview.Option(level.Key, level.Label, level.Tone, level.Key == "Fatal")).ToArray();
    private IReadOnlyDictionary<string, int>? OverviewCounts => _levels is { } levels
        ? OverviewOptions.ToDictionary(option => option.Key, option => CountFor(levels, option.Key)) : null;

    private bool _filtersOpen;
    private string _draftLevel = "";
    private int _draftPeriod;
    private int ActiveFilterCount => (_level.Length > 0 ? 1 : 0) + (_hours != DefaultHours ? 1 : 0);

    private void OpenFilters()
    {
        _draftLevel = _level;
        _draftPeriod = _hours;
        _filtersOpen = true;
    }

    private void CloseFilters() => _filtersOpen = false;

    private void ResetDraftFilters()
    {
        _draftLevel = "";
        _draftPeriod = DefaultHours;
    }

    private void ApplyFilters()
    {
        _filtersOpen = false;
        if (_level == _draftLevel && _hours == _draftPeriod) return;
        _level = _draftLevel;
        _hours = _draftPeriod;
        StartFilter();
    }

    private void StartFilter()
    {
        _listLoaded = false;
        _listError = false;
        _filterRevision++;
    }

    private Task RetryLoadingAsync() => _virtualList?.RefreshDataAsync() ?? Task.CompletedTask;

    private void SearchChanged(string? value) { _search = value; StartFilter(); }
    private void LevelChanged(string key) { if (_level != key) { _level = key; StartFilter(); } }
    private void PeriodChanged(int value) { _hours = value; StartFilter(); }

    private void ResetFilters()
    {
        _search = null;
        _level = "";
        _hours = DefaultHours;
        StartFilter();
    }

    private async Task OpenAsync(SystemLogSummary entry)
    {
        CloseDetail();
        _selected = entry;
        _detailLoading = true;
        _detailRequest = new CancellationTokenSource();
        var token = _detailRequest.Token;
        var result = await TryRequestAsync<ISystemLogService, SystemLogDetail?>(async (service, _) =>
        {
            try { return await service.GetAsync(entry.Id, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
        }, createScope: true);
        if (token.IsCancellationRequested || IsDisposed) return;

        _detailLoading = false;
        _detail = result.Value;
        _detailError = !result.Succeeded
            ? LastRequestError ?? "دریافت جزئیات انجام نشد."
            : _detail is null ? "این رویداد دیگر در مخزن لاگ موجود نیست." : null;
    }

    private void CloseDetail()
    {
        _detailRequest?.Cancel();
        _detailRequest?.Dispose();
        _detailRequest = null;
        _selected = null;
        _detail = null;
        _detailError = null;
        _detailLoading = false;
        _copyStatus = null;
    }

    private async Task CopyAsync()
    {
        if (_detail is not { } detail) return;
        try
        {
            await JS.InvokeVoidAsync("navigator.clipboard.writeText", JsonSerializer.Serialize(detail, CopyOptions));
            if (_detail == detail) _copyStatus = "کپی شد";
        }
        catch (JSException)
        {
            if (_detail == detail) _copyStatus = "دسترسی به کلیپ‌بورد ممکن نبود";
        }
    }

    public override async ValueTask DisposeAsync()
    {
        CloseDetail();
        await base.DisposeAsync();
    }

    private static string LevelLabel(string? key) =>
        Levels.FirstOrDefault(level => string.Equals(level.Key, key, StringComparison.OrdinalIgnoreCase)).Label ?? key ?? "نامشخص";

    private static string LevelTone(string? key) =>
        Levels.FirstOrDefault(level => string.Equals(level.Key, key, StringComparison.OrdinalIgnoreCase)).Tone ?? "log-verbose";

    private static string FormatDate(DateTime? date) => date?.ToString("yyyy/MM/dd  HH:mm:ss", PersianCulture) ?? "—";
    private static string? MachineDate(DateTime? date) => date?.ToString("s", CultureInfo.InvariantCulture);
}
