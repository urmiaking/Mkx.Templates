using System.Globalization;
using Mkx.Templates.Client.Components.UI;
using System.Text.Json;
using Microsoft.AspNetCore.Components.Web.Virtualization;
using Mkx.Templates.Sdk.Server.Shared.Exceptions;
using Mkx.Templates.Sdk.Shared.Exceptions;
using Mkx.Templates.Shared.Abstractions;
using Mkx.Templates.Shared.DTOs.Auditing;

namespace Mkx.Templates.Client.Pages;

public partial class AuditTrail
{
    private const int DefaultPeriod = 0;
    private static readonly CultureInfo PersianCulture = CultureInfo.GetCultureInfo("fa-IR");
    private static readonly (string Key, string Label, string Tone)[] Levels =
    [
        ("", "همه", "log-all"),
        ("Create", "ایجاد", "log-info"),
        ("Update", "ویرایش", "log-debug"),
        ("Delete", "حذف", "log-error"),
        ("Event", "سفارشی", "log-warning")
    ];

    private Virtualize<AuditSummary>? _virtualList;
    private IReadOnlyList<AuditActionCount>? _levels;
    private bool _listLoaded, _listError;
    private AuditSummary? _selected;
    private AuditDetail? _detail;
    private CancellationTokenSource? _detailRequest;
    private string? _search, _detailError;
    private string _level = "";
    private int _period = DefaultPeriod;
    private int _filterRevision, _total;
    private bool _detailLoading;
    private bool HasFilters => !string.IsNullOrWhiteSpace(_search) || _level.Length > 0 || _period != DefaultPeriod;
    private string PeriodLabel => _period switch
    {
        1 => "امروز",
        7 => "۷ روز اخیر",
        30 => "۳۰ روز اخیر",
        90 => "۹۰ روز اخیر",
        _ => "همه زمان‌ها"
    };

    private int _activeListLoads;

    private async ValueTask<ItemsProviderResult<AuditSummary>> LoadAsync(ItemsProviderRequest request)
    {
        _activeListLoads++;
        try { return await LoadWindowAsync(request); }
        finally { _activeListLoads--; }
    }

    private async ValueTask<ItemsProviderResult<AuditSummary>> LoadWindowAsync(ItemsProviderRequest request)
    {
        var revision = _filterRevision;
        var token = request.CancellationToken;
        DateTime? from = _period == 0 ? null : DateTime.Today.AddDays(1 - _period).ToUniversalTime();
        var filter = new AuditFilter(request.StartIndex, Math.Clamp(request.Count, 1, 100), _search, _level, from);
        AuditWindow? page;
        try
        {
            page = await AuditService.GetWindowAsync(filter, token);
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
            _levels = page.Actions;
        }
        _total = page is null ? 0 : CountFor(page.Actions, filter.Action);
        await InvokeAsync(StateHasChanged);
        return new(page?.Entries.Take(request.Count) ?? [], _total);
    }

    private static int CountFor(IReadOnlyList<AuditActionCount> levels, string? level) => levels
        .Where(item => string.IsNullOrEmpty(level) || string.Equals(item.Action, level, StringComparison.OrdinalIgnoreCase))
        .Sum(item => item.Count);

    private static readonly ActivityOverview.Option[] OverviewOptions = Levels.Select(level =>
        new ActivityOverview.Option(level.Key, level.Label, level.Tone, level.Key == "Fatal")).ToArray();
    private IReadOnlyDictionary<string, int>? OverviewCounts => _levels is { } levels
        ? OverviewOptions.ToDictionary(option => option.Key, option => CountFor(levels, option.Key)) : null;

    private bool _filtersOpen;
    private string _draftLevel = "";
    private int _draftPeriod;
    private int ActiveFilterCount => (_level.Length > 0 ? 1 : 0) + (_period != DefaultPeriod ? 1 : 0);

    private void OpenFilters()
    {
        _draftLevel = _level;
        _draftPeriod = _period;
        _filtersOpen = true;
    }

    private void CloseFilters() => _filtersOpen = false;

    private void ResetDraftFilters()
    {
        _draftLevel = "";
        _draftPeriod = DefaultPeriod;
    }

    private void ApplyFilters()
    {
        _filtersOpen = false;
        if (_level == _draftLevel && _period == _draftPeriod) return;
        _level = _draftLevel;
        _period = _draftPeriod;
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
    private void PeriodChanged(int value) { _period = value; StartFilter(); }

    private void ResetFilters()
    {
        _search = null;
        _level = "";
        _period = DefaultPeriod;
        StartFilter();
    }

    private async Task OpenAsync(AuditSummary entry)
    {
        CloseDetail();
        _selected = entry;
        _detailLoading = true;
        _detailRequest = new CancellationTokenSource();
        var token = _detailRequest.Token;
        var result = await TryRequestAsync<IAuditTrailService, AuditDetail?>(async (service, ct) =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, token);
            try { return await service.GetAsync(entry.Id, linked.Token); }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { return null; }
        }, createScope: true);
        if (token.IsCancellationRequested || IsDisposed) return;

        _detailLoading = false;
        _detail = result.Value;
        _detailError = !result.Succeeded
            ? LastRequestError ?? "دریافت جزئیات انجام نشد."
            : _detail is null ? "این تغییر دیگر در تاریخچه موجود نیست." : null;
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
    }

    private Task RetryDetailAsync() => _selected is { } selected ? OpenAsync(selected) : Task.CompletedTask;

    public override async ValueTask DisposeAsync()
    {
        CloseDetail();
        await base.DisposeAsync();
    }

    private static string LevelTone(string? key) =>
        Levels.FirstOrDefault(level => string.Equals(level.Key, key, StringComparison.OrdinalIgnoreCase)).Tone ?? "log-warning";

    private static string FormatDate(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().ToString("yyyy/MM/dd  HH:mm:ss", PersianCulture);
    private static string ActorLabel(AuditSummary row) => !string.IsNullOrWhiteSpace(row.ActorFullName) ? row.ActorFullName : row.ActorName ?? (row.Source == "System" ? "سامانه" : "کاربر ناشناس");
    private static bool HasActorUsername(AuditSummary row) => !string.IsNullOrWhiteSpace(row.ActorFullName) && !string.IsNullOrWhiteSpace(row.ActorName) && row.ActorFullName != row.ActorName;
    private static string SourceLabel(string source) => source switch { "API" => "رابط API", "Web" => "وب", "System" => "سیستمی", _ => source };
    private static string ActionLabel(string action) => action switch { "Create" => "ایجاد", "Update" => "ویرایش", "Delete" => "حذف", "Event" => "رویداد", _ => action };
    private static string ActionClass(string action) => action switch { "Create" => "audit-create", "Update" => "audit-update", "Delete" => "audit-delete", _ => "" };
    private static string ActionIcon(string action) => action switch { "Create" => "plus", "Update" => "edit", "Delete" => "trash", _ => "history" };
    private static string EntityLabel(string entity) => entity switch { "AppUser" => "کاربر", "AppRole" => "نقش", "AppUserRole" => "نقش کاربر", "AppUserClaim" => "دسترسی کاربر", "AppRoleClaim" => "دسترسی نقش",
#if (IncludeSample)
        "SampleItem" => "رکورد نمونه",
#endif
        _ => entity };
    private static string PropertyLabel(string property) => property switch { "Name" => "نام", "UserName" => "نام کاربری", "Description" => "توضیحات", "UserId" => "شناسه کاربر", "RoleId" => "شناسه نقش", "ClaimType" => "نوع دسترسی", _ => property };
    private static string ValueLabel(string? value) => value is null ? "— بدون مقدار —" : value.Length == 0 ? "— خالی —" : value;
}
