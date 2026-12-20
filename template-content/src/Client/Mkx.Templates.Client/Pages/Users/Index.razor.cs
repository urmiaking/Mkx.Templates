using Mkx.Templates.Sdk.Server.Shared.Data;
using Mkx.Templates.Client.Pages.Users.Components;
using Mkx.Templates.Shared.Abstractions;
using Mkx.Templates.Shared.DTOs.Claims;
using Mkx.Templates.Shared.DTOs.Users;
using Mkx.Templates.Client.Components.UI;

namespace Mkx.Templates.Client.Pages.Users;

public partial class Index
{
    private UiCardList<UserDto>? _table;
    private UiTextField? _searchField;
    private bool _loadFailed;
    private string _searchQuery = string.Empty;
    private bool _isDisabled;
    private string _role = "", _claims = "", _draftRole = "", _draftClaims = "";
    private bool _filtersOpen;
    private int ActiveFilterCount => (_role.Length > 0 ? 1 : 0) + (_claims.Length > 0 ? 1 : 0);
    private bool HasFilters => ActiveFilterCount > 0 || !string.IsNullOrWhiteSpace(_searchQuery);

    private UserBrowse Browse => new(_role.Length == 0 ? null : _role,
        _claims == "yes" ? true : _claims == "no" ? false : null);

    private async Task RoleChanged(string value) { _role = value ?? ""; await LoadUsersAsync(); }
    private async Task ClaimsChanged(string value) { _claims = value ?? ""; await LoadUsersAsync(); }

    private void OpenFilters()
    {
        _draftRole = _role;
        _draftClaims = _claims;
        _filtersOpen = true;
    }
    private void CloseFilters() => _filtersOpen = false;
    private void ResetDraftFilters() { _draftRole = ""; _draftClaims = ""; }
    private async Task ApplyFilters()
    {
        _filtersOpen = false;
        if (_role == _draftRole && _claims == _draftClaims) return;
        _role = _draftRole;
        _claims = _draftClaims;
        await LoadUsersAsync();
    }
    private async Task ResetFilters()
    {
        _searchQuery = "";
        _role = "";
        _claims = "";
        await LoadUsersAsync();
    }

    private async Task ClearEmptyFilters()
    {
        if (_searchField is not null) await _searchField.FocusAsync();
        await ResetFilters();
    }

    protected override async Task OnInitializedAsync()
    {
        await base.OnInitializedAsync();
        var enabled = await TryRequestAsync<IUserManagementService, bool>((s, ct) => s.IsUserManagementEnabledAsync(ct));
        _loadFailed = !enabled.Succeeded;
        _isDisabled = enabled.Succeeded && !enabled.Value;
    }
    private async Task<CardListBatch<UserDto>> LoadPageAsync(CardListRequest request, CancellationToken token)
    {
        var filter = new RequestFilter(request.Skip, request.Take, _searchQuery);
        var browse = Browse;
        var result = await TryRequestAsync<IUserManagementService, PagedList<UserDto>?>(async (service, ct) =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, token);
            try { return await service.GetUsersAsync(filter, linked.Token, browse); }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { return null; }
        }, createScope: true);
        token.ThrowIfCancellationRequested();
        return new(result.Value?.Data ?? [], result.Value?.Total ?? 0,
            result.Succeeded ? null : LastRequestError ?? "دریافت اطلاعات انجام نشد.");
    }
    private async Task SearchChanged(string value)
    {
        _searchQuery = value;
        if (_table is not null) { await _table.ReloadAsync(); }
    }
    private Task LoadUsersAsync() => _table?.ReloadAsync() ?? Task.CompletedTask;
    private Task RefreshUsersAsync() => _table?.RefreshAsync() ?? Task.CompletedTask;

    private async Task OpenAddUserDialog()
    {
        var model = new UserDialog.UserModel();
        var parameters = new DialogParameters<UserDialog>
        {
            { x => x.IsEdit, false },
            { x => x.Model, model }
        };

        var options = new DialogOptions { BackdropClick = false, CloseOnEscapeKey = false, MaxWidth = MaxWidth.Small, FullWidth = true };
        var dialog = await DialogService.ShowAsync<UserDialog>("افزودن کاربر جدید", parameters, options);
        var result = await dialog.Result;

        if (result is { Canceled: false }) await RefreshUsersAsync();
    }

    private async Task OpenEditUserDialog(UserDto user)
    {
        var model = new UserDialog.UserModel
        {
            Id = user.Id,
            Name = user.Name,
            UserName = user.UserName,
            Email = user.Email,
            PhoneNumber = user.PhoneNumber,
            SelectedRoles = [.. user.Roles]
        };

        var parameters = new DialogParameters<UserDialog>
        {
            { x => x.IsEdit, true },
            { x => x.Model, model }
        };

        var options = new DialogOptions { BackdropClick = false, CloseOnEscapeKey = false, MaxWidth = MaxWidth.Small, FullWidth = true };
        var dialog = await DialogService.ShowAsync<UserDialog>("ویرایش اطلاعات کاربر", parameters, options);
        var result = await dialog.Result;

        if (result is { Canceled: false }) await RefreshUsersAsync();
    }

    private async Task ManageUserClaims(UserDto user)
    {
        List<PolicyTreeNodeDto>? tree = null;

        await SendRequestAsync<IUserManagementService, List<PolicyTreeNodeDto>>(
            (service, ct) => service.GetUserClaimsTreeAsync(user.Id, ct),
            resTree => tree = resTree);

        StateHasChanged();

        if (tree == null) return;

        var parameters = new DialogParameters<ClaimsTreeDialog>
        {
            { x => x.InitialTree, tree }
        };

        var options = new DialogOptions { CloseButton = true, MaxWidth = MaxWidth.Medium, FullWidth = true };
        var dialog = await DialogService.ShowAsync<ClaimsTreeDialog>($"مدیریت دسترسی‌های کاربر: {user.Name}", parameters, options);
        var result = await dialog.Result;

        if (result is { Canceled: false, Data: List<string> grantedClaims })
        {
            await SendRequestAsync<IUserManagementService>(
                (service, ct) => service.UpdateUserClaimsAsync(user.Id, grantedClaims, ct),
                async () =>
                {
                    AddSuccessToast($"دسترسی‌های کاربر '{user.Name}' با موفقیت بروزرسانی شد.");
                    await RefreshUsersAsync();
                });
        }
    }

    private async Task ConfirmDeleteUser(UserDto user)
    {
        var confirm = await DialogService.ShowMessageBoxAsync(
            "تایید حذف کاربر",
            $"آیا از حذف کاربر '{user.Name}' (نام کاربری: {user.UserName}) اطمینان دارید؟ این عملیات قابل بازگشت نیست.",
            "بله، حذف شود",
            "انصراف");

        if (confirm == true)
        {
            await SendRequestAsync<IUserManagementService>(
                (service, ct) => service.DeleteUserAsync(user.Id, ct),
                async () =>
                {
                    AddSuccessToast($"کاربر '{user.Name}' با موفقیت حذف شد.");
                    if (_searchField is not null) await _searchField.FocusAsync();
                    await RefreshUsersAsync();
                });
        }
    }
}
