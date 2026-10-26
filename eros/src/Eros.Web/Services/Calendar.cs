using Eros.Web.Data;
using Eros.Web.Domain;
using Microsoft.EntityFrameworkCore;

namespace Eros.Web.Services;

/// <summary>Pure working-day arithmetic (BR-L03): Sunday–Thursday, excluding public holidays.</summary>
public sealed class WorkCalendar(IReadOnlySet<DateOnly> holidays)
{
    public static bool IsWeekend(DateOnly d) => d.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday;

    public bool IsHoliday(DateOnly d) => holidays.Contains(d);

    public bool IsWorkingDay(DateOnly d) => !IsWeekend(d) && !holidays.Contains(d);

    /// <summary>Working days in [start, end], both inclusive.</summary>
    public int CountWorkingDays(DateOnly start, DateOnly end)
    {
        var count = 0;
        for (var d = start; d <= end; d = d.AddDays(1))
            if (IsWorkingDay(d)) count++;
        return count;
    }

    /// <summary>The n-th working day after <paramref name="from"/> (exclusive).</summary>
    public DateOnly AddWorkingDays(DateOnly from, int n)
    {
        var d = from;
        while (n > 0)
        {
            d = d.AddDays(1);
            if (IsWorkingDay(d)) n--;
        }
        return d;
    }

    /// <summary>Working days strictly after <paramref name="fromExclusive"/> up to and including <paramref name="toInclusive"/>.</summary>
    public int WorkingDaysAfter(DateOnly fromExclusive, DateOnly toInclusive) =>
        toInclusive <= fromExclusive ? 0 : CountWorkingDays(fromExclusive.AddDays(1), toInclusive);
}

/// <summary>Working-day calendar backed by the Holidays table (cached until a holiday changes).</summary>
public sealed class CalendarService(IDbContextFactory<ErosDb> dbFactory)
{
    private volatile WorkCalendar? _cache;
    private List<Holiday>? _holidays;

    public WorkCalendar Current
    {
        get
        {
            var c = _cache;
            if (c != null) return c;
            using var db = dbFactory.CreateDbContext();
            var list = db.Holidays.AsNoTracking().OrderBy(h => h.Date).ToList();
            _holidays = list;
            c = new WorkCalendar(list.Select(h => h.Date).ToHashSet());
            _cache = c;
            return c;
        }
    }

    public IReadOnlyList<Holiday> HolidaysBetween(DateOnly start, DateOnly end)
    {
        _ = Current;
        return (_holidays ?? []).Where(h => h.Date >= start && h.Date <= end && !WorkCalendar.IsWeekend(h.Date)).ToList();
    }

    public void Invalidate() => _cache = null;

    public decimal LeaveDays(DateOnly start, DateOnly end, bool halfDay)
    {
        var days = Current.CountWorkingDays(start, end);
        return halfDay && start == end && days == 1 ? 0.5m : days;
    }
}

/// <summary>Order pricing (BR-O04 — BR-O07).</summary>
public static class OrderMath
{
    public const decimal VatRate = 0.14m;
    public const decimal AdminThreshold = 10_000m;
    public const decimal JustificationThreshold = 5_000m;
    public const decimal MaxTotal = 50_000m;
    public const int MaxLines = 10;

    public static decimal LineTotal(decimal unitPrice, int qty) => unitPrice * qty;

    public static decimal Vat(decimal subtotal) => Math.Round(subtotal * VatRate, 2, MidpointRounding.AwayFromZero);

    public static (decimal Subtotal, decimal Vat, decimal Total) Totals(IEnumerable<(decimal UnitPrice, int Qty)> lines)
    {
        var subtotal = lines.Sum(l => LineTotal(l.UnitPrice, l.Qty));
        var vat = Vat(subtotal);
        return (subtotal, vat, subtotal + vat);
    }

    /// <summary>BR-O06: Admin approval for totals strictly greater than EGP 10,000.00.</summary>
    public static bool NeedsAdmin(decimal total) => total > AdminThreshold;
}
