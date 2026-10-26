using Eros.Web.Data;
using Eros.Web.Domain;
using Eros.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Eros.Web.Services;

public static class Events
{
    public const string Submitted = "SUBMITTED";
    public const string Resubmitted = "RESUBMITTED";
    public const string StepApproved = "STEP_APPROVED";
    public const string WaitingApproval = "WAITING_APPROVAL";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    public const string Returned = "RETURNED";
    public const string Cancelled = "CANCELLED";
    public const string Escalated = "ESCALATED";
    public const string EscalatedAway = "ESCALATED_AWAY";
    public const string EscalatedOwner = "ESCALATED_OWNER";
    public const string Completed = "COMPLETED";
    public const string Ordered = "ORDERED";
    public const string Delivered = "DELIVERED";
}

public sealed record NotificationItem(int Id, int RequestId, string RequestNo, string Event, string OwnerNameEn, string? OwnerNameAr, bool Read, DateTime CreatedAt);

/// <summary>In-app notifications and the email outbox (US-023).</summary>
public sealed class NotificationService(IDbContextFactory<ErosDb> dbFactory, Translations translations, IClock clock, IConfiguration config)
{
    private string BaseUrl => config["Eros:PublicBaseUrl"]?.TrimEnd('/') ?? "http://localhost:5173";

    /// <summary>Queues notifications on the given (not yet saved) context.</summary>
    public async Task NotifyAsync(ErosDb db, Request r, string evt, IEnumerable<int> userIds, bool email = true)
    {
        var ids = userIds.Distinct().ToList();
        if (ids.Count == 0) return;
        var recipients = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && u.Status == UserStatus.Active).ToListAsync();
        var owner = r.Owner ?? await db.Users.AsNoTracking().FirstAsync(u => u.Id == r.OwnerId);
        var now = clock.UtcNow;
        foreach (var u in recipients)
        {
            db.Notifications.Add(new Notification { UserId = u.Id, Request = r, Event = evt, CreatedAt = now });
            if (!email) continue;
            var lang = u.Language == "ar" ? "ar" : "en";
            string T(string key) => translations.Get(lang, key)
                .Replace("{no}", r.RequestNo)
                .Replace("{owner}", owner.Name(lang))
                .Replace("{name}", u.Name(lang));
            db.EmailOutbox.Add(new EmailMessage
            {
                To = u.Email,
                Language = lang,
                SentAt = now,
                Subject = $"[EROS] {r.RequestNo} – {T("event." + evt)}",
                Body = $"{T("email.greeting")}\n\n{T("notif." + evt)}\n\n{T("email.open")}: {BaseUrl}/requests/{r.Id}\n\n{T("email.footer")}"
            });
        }
    }

    /// <summary>Users who can act on the request's current step (current approver or the HR / Admin pool), excluding the owner.</summary>
    public static async Task<List<int>> ApproversOfAsync(ErosDb db, Request r)
    {
        return r.CurrentStep switch
        {
            ApprovalStep.Manager when r.CurrentApproverId.HasValue => [r.CurrentApproverId.Value],
            ApprovalStep.Hr => await db.Users.Where(u => u.Role == Role.HrOfficer && u.Status == UserStatus.Active && u.Id != r.OwnerId).Select(u => u.Id).ToListAsync(),
            ApprovalStep.Admin => await db.Users.Where(u => u.Role == Role.Admin && u.Status == UserStatus.Active && u.Id != r.OwnerId).Select(u => u.Id).ToListAsync(),
            _ => []
        };
    }

    public async Task<(int Unread, List<NotificationItem> Items)> LatestAsync(int userId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var unread = await db.Notifications.CountAsync(n => n.UserId == userId && !n.Read);
        var items = await db.Notifications.AsNoTracking()
            .Where(n => n.UserId == userId)
            .OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id)
            .Take(20)
            .Select(n => new NotificationItem(n.Id, n.RequestId, n.Request!.RequestNo, n.Event, n.Request.Owner!.NameEn, n.Request.Owner.NameAr, n.Read, n.CreatedAt))
            .ToListAsync();
        return (unread, items);
    }

    public async Task<int> UnreadCountAsync(int userId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Notifications.CountAsync(n => n.UserId == userId && !n.Read);
    }

    public async Task MarkReadAsync(int userId, int id)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var n = await db.Notifications.FirstOrDefaultAsync(x => x.Id == id && x.UserId == userId) ?? throw AppException.NotFound();
        n.Read = true;
        await db.SaveChangesAsync();
    }

    public async Task MarkAllReadAsync(int userId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Notifications.Where(n => n.UserId == userId && !n.Read).ExecuteUpdateAsync(x => x.SetProperty(n => n.Read, true));
    }
}
