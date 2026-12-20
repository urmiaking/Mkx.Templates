# Mkx UI — component catalog and agent usage

## Reuse first, not reuse only

Before creating a component or styling a form, inspect this catalog and the closest existing component in `src/Client/Mkx.Templates.Client/Components/UI/` (the namespace is renamed when generating a project). Prefer the existing API if it meets the requirement. Extend backward-compatibly when a reusable need is missing; create a new component when the interaction or domain genuinely differs. Do not force product UX into a generic widget. Product pages, business workflows, branding and layout remain freely designed.

The components are source-owned, not a separate NuGet package. Use semantic tokens in `app.css` and `ui-components.css`, scoped CSS where appropriate, and the existing native Blazor controls. Do not introduce MudBlazor or another UI runtime for a simple primitive. Keep model values typed and unformatted (use Persian display only), validate server-side, use RTL logical CSS, label controls, preserve keyboard focus, support light/dark and reduced motion, and avoid arbitrary pixel widths. For account pages using static SSR, use native EditForm/Input*; do not depend on interactive picker events or WASM-only services.

## Catalog

| Need | Component | Contract / selection rule |
|---|---|---|
| Action | UiButton, UiIconButton | Variant, Color, StartIcon, Disabled, OnClick; explicit accessible name for icon-only buttons |
| Text / search | UiTextField, UiSearchField | Value / ValueChanged; For, Required, ErrorText on text field; cancellable DebounceInterval for search |
| Short choices | UiSelect, UiSelectItem | T, Value, Label, ChildContent; native keyboard/picker fallback |
| Searchable single | UiSearchableSelect | T, Items, Value, ValueChanged, ItemTemplate, ValueTemplate, Required, Clearable, For, ErrorText |
| Searchable multiple | UiMultiSelect | T, Items, IReadOnlyList<T> Value, ValueChanged, ItemTemplate, Required, Clearable, For |
| Binary / alternatives | UiSwitch, UiCheckBox, UiRadioGroup | Value binding; switch for immediate binary setting; checkbox for selection/consent; radio for mutually exclusive choices |
| Numbers / time | UiNumberField, UiTimeField | Typed native InputNumber / InputDate, use @bind-Value (ValueExpression); use EditForm for validation, Min/Max/Step where applicable |
| Persian date | UiPersianDateField | DateOnly? Value, Min, Max, Required, Disabled, For, ErrorText; 1300–1600 Solar Hijri selection range; no business calendar logic |
| File selection | UiFileUpload | OnChange, Accept, Multiple, Disabled, ShowPreview; local drag/drop and bounded raster image thumbnails; clear emits FileCount = 0. Caller owns file count/size/type validation and streaming; never trust browser metadata |
| OTP | UiOtpField | Existing secure recovery/verification pattern; see UI_GUIDE |
| Form | UiForm | Existing custom validation contract (Model, Validation, ValidateAsync); use EditForm for native Input* controls |
| Compact choices | UiSegmentedControl, UiChoiceCard | Value or Selected binding; option selection (not navigation) |
| Section switch | UiTabs | Value / ValueChanged, Items, ChildContent; grouped buttons, parent controls content |
| Disclosure | UiAccordion | Title, Caption, Icon, ChildContent |
| Overlay | UiModal, UiDialog, UiConfirmation, UiDrawer, UiBottomSheet | native dialog; explicit caller-owned close; drawer/sheet Body and Footer, Busy and dismissal policy |
| Floating content | UiPopover, UiDropdownMenu | anchored popover, TriggerContent, ChildContent; CloseAsync; dropdown Items / OnSelect |
| Data | UiTable, UiCardList, UiPagination, UiTableSortLabel | table paging is zero-based; server filtering before paging; bounded data fetch; card list for incremental loading |
| List toolbar | UiFilterBar | Search / SearchChanged, Filters, Actions; composition only, parent owns filtering |
| Dashboard | UiMetricCard | Label, Value, Icon, Tone, Href or OnClick |
| Feedback | UiAlert, UiBadge, UiProgress, UiSkeleton, UiEmptyState, UiToastHost | semantic Severity / actual progress / independent loading and empty states; actionable retry and toast on failure |
| Identity | UiAvatar | Name, Src, Size; fallback initials with separators |
| Navigation | UiBreadcrumbs, UiIcon | reuse existing semantic icon names |

## Typed choices

```razor
<UiSearchableSelect T="Guid?" Label="مسئول" Items="people"
                    @bind-Value="model.AssigneeId" For="() => model.AssigneeId" Required="true" />
<UiMultiSelect T="Guid" Label="اعضا" Items="members"
               @bind-Value="selectedMembers" />
```

```csharp
IReadOnlyList<UiOption<Guid?>> people = [
    new(Guid.Parse("a197bda3-52bf-4f1c-9af9-018f68fe9d42"), "کاربر نمونه", "example")
];
IReadOnlyList<UiOption<Guid>> members = [];
IReadOnlyList<Guid> selectedMembers = [];
```

Use unique stable keys. SearchText contains optional aliases. Single selection can clear when T is nullable/reference type and Required is false. Selected values must exist in Items for a label to be displayed; include the selected entry when updating options. The current picker filters a **bounded in-memory list** and is not a virtualized remote autocomplete. For large directories, use a server-backed search with debounce/cancellation and a bounded result list; do not load all records or pretend local filtering is server search.

```razor
<UiSearchableSelect T="Guid?" Label="کاربر" Items="people" @bind-Value="selectedId">
    <ItemTemplate Context="option"><strong>@option.Label</strong></ItemTemplate>
</UiSearchableSelect>

<UiPersianDateField Label="تاریخ تحویل" @bind-Value="deliveryDate" Min="DateOnly.FromDateTime(DateTime.Today)" />
<UiSwitch Label="فعال" @bind-Value="enabled" />
<UiPagination @bind-Page="page" PageCount="pageCount" TotalItems="total" />
```

DateOnly stores a calendar-independent date; do not persist a formatted Persian string. Today follows the browser's local date; product-specific time zones should be explicit business inputs rather than changing the calendar component.

## Overlays

Use native top-layer dialogs for modal actions. Keep only one scrollable body in drawer/sheet, with header/footer fixed. Inside dialogs use UiSearchableSelect / UiPersianDateField rather than inline-expanded lists. The shared ui-picker.js owns floating placement, outside/focus dismissal and Escape isolation. A browser without native Popover gets an inline fallback to avoid transformed ancestor clipping; it is less compact. Do not add a second positioning or modal engine.

```razor
@if (showDetails)
{
    <UiDrawer Title="جزئیات" OnClose="() => showDetails = false">
        <ChildContent><p>محتوا</p></ChildContent>
        <Footer><UiButton OnClick="() => showDetails = false">بستن</UiButton></Footer>
    </UiDrawer>
}
```

The caller owns visibility, save/dirty confirmation, permissions and server operations. Set Busy or disable dismissal during a mutation; never close on failed save.

## Optional larger patterns

For complete application-page compositions, start with the relevant [recipe](UI_PATTERNS.md). The Debug/Development workspace at `/dev/components/patterns` reuses the components on this page. Use a primitive under `Components/Patterns` only when its behavior is needed; a native or product-specific control remains a valid choice.

## Component Playground

Run the generated application with Debug configuration and Development environment, then open `/dev/components`. The page contains live examples, disabled/error states and copyable usage snippets. Snippets assume the sample variables are defined in the consuming page; inspect ComponentPlayground.razor for their declarations. The catalog is source documentation, not a public product feature; the server returns 404 outside Development and Release builds exclude the playground files. No product data is used.

When changing a primitive, add/update the example, include keyboard, focus, empty/disabled/error, light/dark, RTL and narrow viewport checks, and verify it inside a real modal if it opens an overlay. Run `scripts/verify.ps1` and the optional real-browser regression script for components. Do not declare a check passed from source inspection alone.

## Interaction motion and file selection
Use the shared shimmer for all skeletons. Playground entry and section changes animate grouped cards, and drawer entry follows its logical horizontal edge while bottom sheets rise vertically. Keep feedback transitions brief and respect prefers-reduced-motion. SearchField composes TextField with LeadingIcon and cancellable debounce, not an external icon next to a label.

`UiTextField.DescriptionId` adds caller-provided guidance to the field's accessible description alongside its validation message. Call `FocusAsync()` on a rendered field to restore focus after a nearby action. `UiCardList.ReloadAsync()` resets paging for a new query. Use `RefreshAsync()` after a mutation in the same query to preserve keyed rows while it fetches the loaded prefix up to the 100-record request limit.

UiFileUpload uses the native InputFile selection event for browsing and drag/drop. Previews are local blob URLs, limited to 12 listed files and raster images of at most 10 MiB each. URLs are revoked on replacement or disposal. Dropping invalid accept types or too many files into a single picker preserves the prior selection. Clearing all files emits an empty selection (FileCount == 0); callers must handle it and must not retain old IBrowserFile references after selection changes. No automatic transfer or PDF rendering is performed. Server-side validation is mandatory.
The Persian date picker uses a short keyed calendar view entrance (day, month, year) with reduced-motion support; the popover and its header/footer remain mounted.
