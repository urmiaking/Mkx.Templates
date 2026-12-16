namespace Mkx.Tools;

internal sealed partial class ScaffoldRender
{
    private void RenderUi()
    {
        var columns = s.Columns.Select(c => fields.Single(f => f.Name == c.Name)).ToArray();
        var headers = JoinLines(columns.Select(f => f.Raw.Sort
            ? $"""            <th><UiTableSortLabel T="{Dto}" SortLabel="{f.Name}">{f.Raw.Label}</UiTableSortLabel></th>"""
            : $"            <th>{f.Raw.Label}</th>"));
        var cells = JoinLines(columns.Select(f => $"""            <td data-label="{f.Raw.Label}">{(f.Raw.Type == "boolean" ? $"@(context.{f.Name} is true ? \"بله\" : context.{f.Name} is false ? \"خیر\" : \"–\")" : $"@context.{f.Name}")}</td>"""));
        var search = fields.Any(f => f.Raw.Search);
        var actions = new List<string>();
        if (s.Update) actions.Add("""                <UiIconButton Icon="edit" aria-label="ویرایش" OnClick="@(() => EditAsync(context))" Disabled="IsBusy" />""");
        if (s.Delete) actions.Add("""                <UiIconButton Icon="trash" aria-label="حذف" Color="Color.Error" OnClick="@(() => DeleteAsync(context))" Disabled="IsBusy" />""");
        var toolbar = new List<string>();
        if (search) toolbar.Add("""        <UiTextField Label="جست‌وجو" Value="@_search" ValueChanged="SearchAsync" DebounceInterval="350" />""");
        foreach (var f in Browsable)
        {
            var callback = $"""@((ChangeEventArgs e) => FilterAsync("{f.Name}", e.Value?.ToString()))""";
            if (f.Raw.Type == "boolean")
                toolbar.Add($$"""
                        <label class="ui-field">{{f.Raw.Label}} <select aria-label="{{f.Raw.Label}}" value="@FilterValue("{{f.Name}}")" @onchange='{{callback}}'>
                            <option value="">همه</option><option value="true">بله</option><option value="false">خیر</option>
                        </select></label>
                    """);
            else
            {
                var type = f.Raw.Type switch { "date" => "date", "integer" or "decimal" => "number", _ => "text" };
                var step = f.Raw.Type switch { "integer" => "step=\"1\"", "decimal" => "step=\"0.0001\"", _ => "" };
                toolbar.Add($$"""
                        <label class="ui-field">{{f.Raw.Label}} <input type="{{type}}" {{step}} aria-label="{{f.Raw.Label}}" value="@FilterValue("{{f.Name}}")" @onchange='{{callback}}' /></label>
                    """);
            }
        }
        if (s.Create) toolbar.Add($$"""
                    <AuthorizeView Policy="@{{s.ManagePolicy}}"><UiButton OnClick="@(() => EditAsync(null))" Color="Color.Primary" Variant="Variant.Filled" Disabled="IsBusy">افزودن</UiButton></AuthorizeView>
            """);
        var addActions = actions.Count > 0 ? $$"""
                        <td data-label="عملیات"><AuthorizeView Policy="@{{s.ManagePolicy}}" Context="authorization">
                {{JoinLines(actions)}}
                        </AuthorizeView></td>
                """ : "";
        Add("ui", "client", $"Pages/{collection}.razor", $$"""
            @using {{Dtos}}
            @attribute [Route({{Routes}}.Page)]
            @attribute [Authorize(Policy = {{s.ViewPolicy}})]
            @inherits AppComponentBase
            <PageTitle>{{s.Label}}</PageTitle>
            <AccountShell Title="{{s.Label}}" Eyebrow="فضای کار">
                <div class="ui-stack mb-4 ui-row">
            {{JoinLines(toolbar)}}
                </div>
            {{(Browse ? """    @if (_filterError is not null) { <div class="ui-alert ui-alert-error" role="alert">@_filterError</div> }""" : "")}}
                @if (_loadFailed)
                {
                    <div class="ui-alert mb-3 ui-alert-error" role="alert">@LastRequestError <UiButton OnClick="ReloadAsync" Disabled="IsBusy">تلاش دوباره</UiButton></div>
                }
                <UiTable T="{{Dto}}" @ref="_table" ServerData="LoadAsync" RowsPerPage="25">
                    <HeaderContent>
            {{headers}}
            {{(actions.Count > 0 ? "            <th>عملیات</th>" : "")}}
                    </HeaderContent>
                    <RowTemplate>
            {{cells}}
            {{addActions}}
                    </RowTemplate>
                    <NoRecordsContent><p class="pa-4">@(_loadFailed ? "دریافت اطلاعات انجام نشد." : "موردی یافت نشد.")</p></NoRecordsContent>
                </UiTable>
            </AccountShell>
            """);

        var pieces = new List<string>();
        if (search) pieces.Add("""
                private string? _search;
                private async Task SearchAsync(string? value)
                {
                    _search = value;
                    if (_table is not null) { _table.NavigateTo(0); await _table.ReloadServerData(); }
                }
            """);
        if (Browse)
        {
            var cases = JoinLines(Browsable.Where(f => f.Raw.Type != "string").Select(f =>
                $"""            "{f.Name}" => {ParseFilter(f, "value", false)},"""));
            pieces.Add($$"""
                    private readonly Dictionary<string, string?> _filters = new(StringComparer.Ordinal);
                    private string? _filterError;
                    private string? FilterValue(string field) => _filters.GetValueOrDefault(field);
                    private async Task FilterAsync(string field, string? value)
                    {
                        var valid = string.IsNullOrWhiteSpace(value) || field switch
                        {
                {{cases}}
                            _ => value.Length <= 200
                        };
                        if (!valid) { _filterError = "مقدار فیلتر معتبر نیست."; return; }
                        _filterError = null;
                        _filters[field] = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
                        if (_table is not null) { _table.NavigateTo(0); await _table.ReloadServerData(); }
                    }
                    private {{ent}}Browse Browse() => new({{Join(Browsable.Select(f => ParseFilter(f, $"FilterValue(\"{f.Name}\")", true)))}});
                """);
        }
        if (s.Edit)
        {
            var guard = !s.Create ? "        if (item is null) return;\n" : !s.Update ? "        if (item is not null) return;\n" : "";
            pieces.Add($$"""
                    private async Task EditAsync({{Dto}}? item)
                    {
                {{guard}}        var dialog = await DialogService.ShowAsync<{{ent}}Editor>(item is null ? "افزودن" : "ویرایش",
                            new DialogParameters<{{ent}}Editor> { { x => x.Item, item } },
                            new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, BackdropClick = false, CloseOnEscapeKey = false });
                        if (await dialog.Result is { Canceled: false }) await ReloadAsync();
                    }
                """);
        }
        if (s.Delete) pieces.Add($$"""
                private async Task DeleteAsync({{Dto}} item)
                {
                    if (IsBusy || await DialogService.ShowMessageBoxAsync("حذف", "رکورد حذف شود؟", yesText: "حذف", cancelText: "انصراف") != true) return;
                    var result = await TryRequestAsync<{{Contract}}, bool>(async (service, token) =>
                    {
                        await service.DeleteAsync(item.Id{{(s.Concurrency ? ", item.Version" : "")}}, token);
                        return true;
                    });
                    if (result.Succeeded) { AddSuccessToast("حذف شد."); await ReloadAsync(); }
                }
            """);
        Add("ui", "client", $"Pages/{collection}.razor.cs", $$"""
            using {{sdkServerShared}}.Data;
            using {{shared}}.Abstractions;
            using {{Dtos}};
            using {{client}}.Components.UI;
            {{(s.Edit ? $"using {client}.Components.{collection};" : "")}}

            namespace {{client}}.Pages;

            public partial class {{collection}}
            {
                private UiTable<{{Dto}}>? _table;
                private bool _loadFailed;

                private async Task<TableData<{{Dto}}>> LoadAsync(TableState state, CancellationToken token)
                {
                    var filter = new RequestFilter(state.Page * state.PageSize, state.PageSize, {{(search ? "_search" : "null")}}, state.SortLabel,
                        state.SortDirection == SortDirection.Descending ? {{sdkServerShared}}.Enums.SortDirection.Descending : {{sdkServerShared}}.Enums.SortDirection.Ascending);
                    var result = await TryRequestAsync<{{Contract}}, PagedList<{{Dto}}>>((service, _) => service.GetAllAsync(filter{{(Browse ? ", Browse()" : "")}}, token));
                    _loadFailed = !result.Succeeded;
                    return new() { Items = result.Value?.Data ?? [], TotalItems = result.Value?.Total ?? 0 };
                }

                private Task ReloadAsync() => _table?.ReloadServerData() ?? Task.CompletedTask;
            {{string.Join("\n\n", pieces)}}
            }
            """);

        if (s.Edit) RenderEditor();
        if (s.Ui.Navigation)
        {
            var path = At("client", "Layout/Components/WorkspaceNavigation.razor");
            var text = Read(path);
            var marker = "@* mkx:feature " + collection + " *@";
            var block = $$"""
                    {{marker}}
                    <AuthorizeView Policy="@{{s.ViewPolicy}}">
                        <NavLink href="@{{Routes}}.Page"><UiIcon Icon="check-circle" /><span>{{s.Label}}</span></NavLink>
                    </AuthorizeView>
                """;
            PatchMatch("ui", path, text, marker, block, @"</nav\s*>", after: false);
        }
    }

    private void RenderEditor()
    {
        var nullable = string.Join('\n', fields.Select(Entry));
        Add("ui", "client", $"Components/{collection}/{ent}Editor.razor", $$"""
            @inherits AppComponentBase
            <NavigationLock ConfirmExternalNavigation="_dirty" OnBeforeInternalNavigation="ConfirmNavigationAsync" />
            <EditForm EditContext="_form" OnSubmit="@(_ => SaveAsync())">
                <UiDialog>
                    <DialogContent>
                        <div class="ui-stack" data-unsaved="@(_dirty ? "true" : "false")">
            {{nullable}}
                            @if (LastRequestError is not null) { <div class="ui-alert ui-alert-error" role="alert">@LastRequestError</div> }
                        </div>
                    </DialogContent>
                    <DialogActions>
                        <UiButton OnClick="CancelAsync" Disabled="IsBusy">انصراف</UiButton>
                        <UiButton OnClick="SaveAsync" Disabled="IsBusy" Color="Color.Primary" Variant="Variant.Filled">@(IsBusy ? "در حال ذخیره…" : "ذخیره")</UiButton>
                    </DialogActions>
                </UiDialog>
            </EditForm>
            """);
        var props = JoinLines(fields.Select(f => $"        public {EditorType(f)} {f.Name} {{ get; set; }}"));
        var hydrate = JoinLines(fields.Select(f =>
            $"        _model.{f.Name} = Item?.{f.Name}{(f.Raw.Type is "guid" or "reference" ? ".ToString()" : "")};"));
        var conversions = JoinLines(fields.Select(f =>
        {
            if (f.Raw.Type is "guid" or "reference")
                return $"        Guid? {f.Param} = Guid.TryParse(_model.{f.Name}, out var parsed{f.Name}) ? parsed{f.Name} : null;";
            return $"        var {f.Param} = _model.{f.Name};";
        }));
        var validations = JoinLines(fields.SelectMany(f =>
        {
            var lines = new List<string>();
            if (f.Raw.Type != "string" && f.Raw.Required)
                lines.Add($"        if ({f.Param} is null) _errors.Add(_form.Field(nameof(EditModel.{f.Name})), {Literal($"{f.Raw.Label} الزامی است.")});");
            if (f.Raw.Type is "guid" or "reference")
            {
                lines.Add($"        if ({f.Param} is null && !string.IsNullOrWhiteSpace(_model.{f.Name})) _errors.Add(_form.Field(nameof(EditModel.{f.Name})), {Literal($"شناسهٔ {f.Raw.Label} معتبر نیست.")});");
                lines.Add($"        if ({f.Param} == Guid.Empty) _errors.Add(_form.Field(nameof(EditModel.{f.Name})), {Literal($"شناسهٔ {f.Raw.Label} معتبر نیست.")});");
            }
            else
                foreach (var e in (f.Raw.Required && f.Raw.Type == "decimal" ? f.FailConditions(f.Param).Where(x => !x.Message.Contains("رقم", StringComparison.Ordinal)).Append(
                    ($"{f.Param}.HasValue && decimal.Round({f.Param}.Value, 4) != {f.Param}.Value", $"{f.Raw.Label} حداکثر چهار رقم اعشار دارد.")) : f.FailConditions(f.Param)))
                    lines.Add($"        if ({e.Item1}) _errors.Add(_form.Field(nameof(EditModel.{f.Name})), {Literal(e.Item2)});");
            return lines;
        }));
        var values = Join(fields.Select(f => f.Raw.Required
            ? f.Raw.Type == "string" ? $"{f.Param}!" : $"{f.Param}.GetValueOrDefault()"
            : f.Param));
        var create = $"service.CreateAsync(new({values}), token)";
        var update = $"service.UpdateAsync(Item!.Id, new({values}{(s.Concurrency ? ", Item.Version" : "")}), token)";
        var call = s.Create && s.Update ? $"Item is null ? {create} : {update}" : s.Create ? create : update;
        Add("ui", "client", $"Components/{collection}/{ent}Editor.razor.cs", $$"""
            using Microsoft.AspNetCore.Components;
            using Microsoft.AspNetCore.Components.Forms;
            using Microsoft.AspNetCore.Components.Routing;
            using {{client}}.Components.UI;
            using {{shared}}.Abstractions;
            using {{Dtos}};

            namespace {{client}}.Components.{{collection}};

            public partial class {{ent}}Editor
            {
                [CascadingParameter] private DialogSession Dialog { get; set; } = default!;
                [Parameter] public {{Dto}}? Item { get; set; }
                private readonly EditModel _model = new();
                private EditContext _form = default!;
                private ValidationMessageStore _errors = default!;
                private bool _dirty;
                private readonly string _prefix = "{{s.Route}}-" + Guid.NewGuid().ToString("N");

                protected override async Task OnInitializedAsync()
                {
            {{hydrate}}
                    _form = new(_model);
                    _errors = new(_form);
                    await base.OnInitializedAsync();
                }

                private void MarkDirty() => _dirty = true;
                private string FieldId(string field) => _prefix + "-" + field;
                private string? Error(string field) => ValidationErrors.TryGetValue(field, out var errors) ? string.Join(" ", errors) : null;
                private Task<bool?> ConfirmDiscardAsync() => DialogService.ShowMessageBoxAsync("تغییرات ذخیره نشده", "تغییرات کنار گذاشته شود؟", yesText: "کنار گذاشتن", cancelText: "ادامه ویرایش");
                private async Task CancelAsync() { if (!_dirty || await ConfirmDiscardAsync() == true) { _dirty = false; Dialog.Cancel(); } }
                private async Task ConfirmNavigationAsync(LocationChangingContext context) { if (_dirty && await ConfirmDiscardAsync() != true) context.PreventNavigation(); }

                private async Task SaveAsync()
                {
                    if (IsBusy) return;
                    _errors.Clear();
                    await _form.ValidateAsync();
            {{conversions}}
            {{validations}}
                    _form.NotifyValidationStateChanged();
                    if (_form.GetValidationMessages().Any()) return;
                    var result = await TryRequestAsync<{{Contract}}, {{Dto}}>((service, token) => {{call}});
                    if (result.Succeeded) { _dirty = false; AddSuccessToast("ذخیره شد."); Dialog.Close(DialogResult.Ok(true)); }
                }

                private sealed class EditModel
                {
            {{props}}
                }
            }
            """);
    }

    private static string EditorType(Field f) => f.Raw.Type is "guid" or "reference" ? "string?" : f.ApiBase + "?";
    private static string Entry(Field f)
    {
        var label = f.Raw.Label + (f.Raw.Required ? " *" : "");
        var value = $"_model.{f.Name}";
        const string indent = "                ";
        var errors = $$"""<ValidationMessage For="@(() => {{value}})" /> @if (Error("{{f.Name}}") is { } error{{f.Name}}) { <small class="ui-color-error">@error{{f.Name}}</small> }""";
        if (f.Raw.Type is "string" or "guid" or "reference")
            return indent + $$"""<div><UiTextField Label="{{label}}" @bind-Value="{{value}}" @bind-Value:after="MarkDirty" Disabled="IsBusy" MaxLength="{{f.Raw.MaxLength ?? 36}}" Lines="{{f.Raw.Lines ?? 1}}" Error="@(Error("{{f.Name}}") is not null)" ErrorText="@Error("{{f.Name}}")" /><ValidationMessage For="@(() => {{value}})" /></div>""";
        if (f.Raw.Type is "integer" or "decimal")
            return indent + $$"""<div><UiNumberField T="{{f.ApiBase}}?" Label="{{label}}" @bind-Value="{{value}}" @bind-Value:after="MarkDirty" Disabled="IsBusy" Step="{{(f.Raw.Type == "integer" ? "1" : "0.0001")}}" {{(f.Raw.Min is { } lo ? $"Min=\"{lo.ToString(System.Globalization.CultureInfo.InvariantCulture)}\"" : "")}} {{(f.Raw.Max is { } hi ? $"Max=\"{hi.ToString(System.Globalization.CultureInfo.InvariantCulture)}\"" : "")}} /> @if (Error("{{f.Name}}") is { } error{{f.Name}}) { <small class="ui-color-error">@error{{f.Name}}</small> }</div>""";
        if (f.Raw.Type == "date")
            return indent + $$"""<div class="ui-field"><label for="@FieldId("{{f.Name}}")">{{label}}</label><InputDate TValue="DateOnly?" id="@FieldId("{{f.Name}}")" @bind-Value="{{value}}" @bind-Value:after="MarkDirty" disabled="@IsBusy" />{{errors}}</div>""";
        return indent + $$"""<div class="ui-field"><label for="@FieldId("{{f.Name}}")">{{label}}</label><InputSelect TValue="bool?" id="@FieldId("{{f.Name}}")" @bind-Value="{{value}}" @bind-Value:after="MarkDirty" disabled="@IsBusy"><option value="">انتخاب نشده</option><option value="true">بله</option><option value="false">خیر</option></InputSelect>{{errors}}</div>""";
    }

    private static string ParseFilter(Field f, string value, bool returnValue)
    {
        if (f.Raw.Type == "string") return value;
        var parser = f.Raw.Type switch
        {
            "integer" => $"int.TryParse({value}, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var {f.Param})",
            "decimal" => $"decimal.TryParse({value}, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var {f.Param})",
            "boolean" => $"bool.TryParse({value}, out var {f.Param})",
            "date" => $"DateOnly.TryParseExact({value}, \"yyyy-MM-dd\", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var {f.Param})",
            _ => $"Guid.TryParse({value}, out var {f.Param})"
        };
        if (!returnValue) return parser.Replace("out var " + f.Param, "out _", StringComparison.Ordinal);
        return $"{parser} ? {f.Param} : null";
    }
}
