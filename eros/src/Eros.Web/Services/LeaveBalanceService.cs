using Eros.Web.Data;
using Eros.Web.Domain;
using Microsoft.EntityFrameworkCore;

namespace Eros.Web.Services;

public sealed record BalanceInfo(LeaveType Type, int Year, decimal Entitlement, decimal CarryOver, decimal Approved, decimal Pending, decimal Available);

/// <summary>BR-L01, BR-L02, BR-L04, BR-L08.</summary>
public sealed class LeaveBalanceService(IDbContextFactory<ErosDb> dbFactory)
{
    public const decimal UnpaidYearLimit = 60m;
    public const decimal MaxCarryOver = 5m;

    public static decimal DefaultEntitlement(LeaveType t) => t switch
    {
        LeaveType.Annual => 21m,
        LeaveType.Sick => 15m,
        _ => 0m
    };

    public async Task<List<BalanceInfo>> GetAllAsync(int userId, int year)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var list = new List<BalanceInfo>();
        foreach (var t in Enum.GetValues<LeaveType>())
            list.Add(await GetAsync(db, userId, year, t, null));
        return list;
    }

    public async Task<BalanceInfo> GetAsync(int userId, int year, LeaveType type, int? excludeRequestId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await GetAsync(db, userId, year, type, excludeRequestId);
    }

    /// <summary>Available = Entitlement + Carry-over − Approved − Pending (PENDING_MANAGER, PENDING_HR) for the type and year.</summary>
    public static async Task<BalanceInfo> GetAsync(ErosDb db, int userId, int year, LeaveType type, int? excludeRequestId)
    {
        var bal = await db.LeaveBalances.AsNoTracking().FirstOrDefaultAsync(b => b.UserId == userId && b.Year == year && b.LeaveType == type);
        var entitlement = bal?.Entitlement ?? DefaultEntitlement(type);
        var carry = type == LeaveType.Annual ? Math.Min(bal?.CarryOver ?? 0m, MaxCarryOver) : 0m;
        var opening = bal?.OpeningUsed ?? 0m;

        var yearStart = new DateOnly(year, 1, 1);
        var yearEnd = new DateOnly(year, 12, 31);
        var rows = await db.Requests.AsNoTracking()
            .Where(r => r.OwnerId == userId && r.Type == RequestType.Leave
                        && (r.Status == RequestStatus.Approved || r.Status == RequestStatus.PendingManager || r.Status == RequestStatus.PendingHr)
                        && r.Leave!.LeaveType == type && r.Leave.StartDate >= yearStart && r.Leave.StartDate <= yearEnd
                        && (excludeRequestId == null || r.Id != excludeRequestId))
            .Select(r => new { r.Status, r.Leave!.WorkingDays })
            .ToListAsync();

        var approved = opening + rows.Where(r => r.Status == RequestStatus.Approved).Sum(r => r.WorkingDays);
        var pending = rows.Where(r => r.Status != RequestStatus.Approved).Sum(r => r.WorkingDays);
        var available = type == LeaveType.Unpaid
            ? UnpaidYearLimit - approved - pending
            : entitlement + carry - approved - pending;
        return new BalanceInfo(type, year, type == LeaveType.Unpaid ? UnpaidYearLimit : entitlement, carry, approved, pending, available);
    }
}
