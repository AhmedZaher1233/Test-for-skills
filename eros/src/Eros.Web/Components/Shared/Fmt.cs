using Eros.Web.Domain;
using Eros.Web.Infrastructure;
using Eros.Web.Services;
using Microsoft.AspNetCore.WebUtilities;

namespace Eros.Web.Components.Shared;

/// <summary>Presentation helpers shared by lists, details and the dashboard.</summary>
public static class Fmt
{
    public static string Name(Loc l, string? en, string? ar) => l.IsRtl && !string.IsNullOrWhiteSpace(ar) ? ar! : en ?? "";

    public static string Days(Loc l, decimal days) => l.T(days == 1 ? "unit.day" : "unit.days", ("count", days));

    public static string Range(Loc l, DateOnly? start, DateOnly? end) =>
        start is null ? "" : start == end || end is null ? l.Date(start) : $"{l.Date(start)} – {l.Date(end)}";

    public static string Summary(Loc l, RequestRow r) => r.Type switch
    {
        RequestType.Leave => r.LeaveType is null || r.StartDate is null
            ? l["summary.incomplete"]
            : $"{l.E(r.LeaveType)} · {Days(l, r.Days)} · {Range(l, r.StartDate, r.EndDate)}",
        RequestType.Order => $"{l.T(r.ItemCount == 1 ? "summary.item" : "summary.items", ("count", r.ItemCount))} · {l.Money(r.Total)}",
        _ => r.DocumentType is null
            ? l["summary.incomplete"]
            : $"{l.E(r.DocumentType)} ({(r.DocumentLanguage == DocumentLanguage.Ar ? "AR" : "EN")})"
    };

    /// <summary>Current approver column: a named manager, or the HR / Admin pool.</summary>
    public static string Approver(Loc l, RequestRow r) => r.Step switch
    {
        ApprovalStep.Manager => Name(l, r.ApproverNameEn, r.ApproverNameAr),
        ApprovalStep.Hr => l["pool.hr"],
        ApprovalStep.Admin => l["pool.admin"],
        _ => "—"
    };

    public static int WaitingDays(CalendarService cal, IClock clock, DateTime? since) =>
        since is null ? 0 : cal.Current.WorkingDaysAfter(DateOnly.FromDateTime(clock.ToLocal(since.Value)), clock.Today);

    public static string FileSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / 1024.0 / 1024.0:0.##} MB"
    };

    public static Dictionary<string, string?> ParseQuery(string uri)
    {
        var q = new Uri(uri).Query;
        return QueryHelpers.ParseQuery(q).ToDictionary(kv => kv.Key, kv => (string?)kv.Value.ToString(), StringComparer.OrdinalIgnoreCase);
    }
}
