using System.Globalization;

namespace Mkx.Templates.Client.Pages.Dev.Patterns;

internal enum OpsState { Approval, Supply, Ready, Delivered, Draft }
internal sealed record OpsOrder(string Number, string Unit, string Item, DateOnly Day, int Quantity, OpsState State, bool Urgent);

internal static class OperationsDemoData
{
    internal static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);
    internal static readonly string[] Units = ["انبار مرکزی", "شعبه غرب", "شعبه شمال", "مرکز تدارکات"];
    internal static readonly string[] Items = ["بسته‌بندی استاندارد", "دستکش ایمنی", "فیلتر صنعتی", "برچسب انبار", "روغن صنعتی", "بست فلزی"];
    internal static readonly OpsState[] States = [OpsState.Approval, OpsState.Supply, OpsState.Ready, OpsState.Delivered, OpsState.Draft];

    internal static readonly IReadOnlyList<OpsOrder> Orders = Enumerable.Range(0, 184).Select(i =>
        new OpsOrder($"RQ-{1426 - i}", Units[(i + i / 7) % Units.Length],
            Items[(i * 5 + i / 13) % Items.Length], Today.AddDays(-(i / 7)),
            4 + (i * 17 % 87), ((i * 13 + i / 5) % 14) switch
            {
                < 2 => OpsState.Approval, < 5 => OpsState.Supply, < 7 => OpsState.Ready,
                < 13 => OpsState.Delivered, _ => OpsState.Draft
            }, i % 19 == 5)).ToArray();
    internal static string Label(OpsState state) => state switch
    {
        OpsState.Approval => "منتظر تأیید", OpsState.Supply => "در حال تأمین",
        OpsState.Ready => "آماده تحویل", OpsState.Delivered => "تحویل‌شده", _ => "پیش‌نویس"
    };
    internal static string Tone(OpsState state) => state switch
    {
        OpsState.Approval => "warning", OpsState.Supply => "info", OpsState.Ready => "ready",
        OpsState.Delivered => "success", _ => "muted"
    };
    internal static string Digits(string value) => new(value.Select(c => c is >= '0' and <= '9' ? (char)('۰' + c - '0') : c).ToArray());
    internal static string Number(int value) => Digits(value.ToString("N0", CultureInfo.GetCultureInfo("fa-IR")));
    internal static string SearchKey(string? text) => new((text ?? "").Replace('ي', 'ی').Replace('ك', 'ک')
        .Where(c => !char.IsWhiteSpace(c) && c != '\u200c').Select(c => c switch
        {
            >= '۰' and <= '۹' => (char)('0' + c - '۰'), >= '٠' and <= '٩' => (char)('0' + c - '٠'), _ => char.ToLowerInvariant(c)
        }).ToArray());
    internal static string Date(DateOnly date, bool year = false)
    {
        var calendar = new PersianCalendar();
        var time = date.ToDateTime(TimeOnly.MinValue);
        return Digits(year ? $"{calendar.GetYear(time):0000}/{calendar.GetMonth(time):00}/{calendar.GetDayOfMonth(time):00}"
            : $"{calendar.GetMonth(time):00}/{calendar.GetDayOfMonth(time):00}");
    }
}
