using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Mkx.Templates.Client.Components.UI;
using Mkx.Templates.Sdk.Server.Shared.Data;
using Mkx.Templates.Shared.Abstractions;
using Mkx.Templates.Shared.DTOs.Auditing;

namespace Mkx.Templates.Client.Pages;

public partial class AuditTrail
{
    private UiTable<AuditSummary>? _table;
    private string? _search, _listError, _detailError;
    private string _action = "";
    private int _period;
    private AuditSummary? _selected;
    private AuditDetail? _detail;
    private bool _detailLoading;
    private int _detailVersion;
    private ElementReference _closeButton;
    private bool HasFilters => !string.IsNullOrWhiteSpace(_search) || _action.Length > 0 || _period != 0;

    private async Task<TableData<AuditSummary>> LoadAsync(TableState state, CancellationToken token)
    {
        DateTime? from = _period == 0 ? null : DateTime.Today.AddDays(1 - _period).ToUniversalTime();
        var filter = new AuditFilter(state.Page * state.PageSize, state.PageSize, _search, _action, from);
        var result = await TryRequestAsync<IAuditTrailService, PagedList<AuditSummary>>(async (service, _) => { try { return await service.GetAllAsync(filter, token); } catch (OperationCanceledException) when (token.IsCancellationRequested) { return new() { Data = [] }; } }, createScope: true);
        if (!token.IsCancellationRequested) { _listError = result.Succeeded ? null : LastRequestError ?? "خطا در دریافت تاریخچه"; await InvokeAsync(StateHasChanged); }
        return new() { Items = result.Value?.Data ?? [], TotalItems = result.Value?.Total ?? 0 };
    }
    private Task ReloadAsync() => _table?.ReloadServerData() ?? Task.CompletedTask;
    private Task FiltersChanged() { _table?.NavigateTo(0); return ReloadAsync(); }
    private Task SearchChanged(string? value) { _search = value; return FiltersChanged(); }
    private Task ActionChanged(string value) { _action = value ?? ""; return FiltersChanged(); }
    private Task PeriodChanged(int value) { _period = value; return FiltersChanged(); }
    private Task ResetAsync() { _search = null; _action = ""; _period = 0; return FiltersChanged(); }

    private async Task OpenAsync(AuditSummary summary)
    {
        var version = ++_detailVersion;
        _selected = summary; _detail = null; _detailError = null; _detailLoading = true;
        var result = await TryRequestAsync<IAuditTrailService, AuditDetail>((service, token) => service.GetAsync(summary.Id, token), createScope: true);
        if (version != _detailVersion || IsDisposed) return;
        _detailLoading = false;
        _detail = result.Value;
        _detailError = result.Succeeded ? null : LastRequestError ?? "خطا در دریافت جزئیات";
    }

    private async Task RetryDetailAsync()
    {
        if (_selected is null) return;
        await _closeButton.FocusAsync(preventScroll: true);
        await OpenAsync(_selected);
    }

    private void CloseDetail() { ++_detailVersion; _selected = null; _detail = null; _detailLoading = false; }
    private static string FormatDate(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().ToString("yyyy/MM/dd  HH:mm:ss", CultureInfo.GetCultureInfo("fa-IR"));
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
