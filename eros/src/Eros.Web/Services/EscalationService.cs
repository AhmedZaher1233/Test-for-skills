using Eros.Web.Data;
using Eros.Web.Domain;
using Eros.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Eros.Web.Services;

/// <summary>BR-R08 / US-017: requests waiting at the Manager step for more than 3 working days move one level up.</summary>
public sealed class EscalationService(IDbContextFactory<ErosDb> dbFactory, IClock clock, CalendarService calendar, NotificationService notifications)
{
    public const int ThresholdWorkingDays = 3;

    public async Task<int> RunAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var today = clock.Today;
        var candidates = await db.Requests
            .Include(r => r.Owner).Include(r => r.CurrentApprover).Include(r => r.Leave).Include(r => r.Order)
            .Where(r => r.Status == RequestStatus.PendingManager && !r.Escalated && r.StepEnteredAt != null)
            .ToListAsync();

        var count = 0;
        foreach (var r in candidates)
        {
            var entered = DateOnly.FromDateTime(clock.ToLocal(r.StepEnteredAt!.Value));
            if (calendar.Current.WorkingDaysAfter(entered, today) <= ThresholdWorkingDays) continue;

            var oldManager = r.CurrentApprover;
            var next = oldManager?.ManagerId is { } mid ? await db.Users.FirstOrDefaultAsync(u => u.Id == mid) : null;
            if (next is { Status: UserStatus.Active } && next.Id != r.OwnerId)
            {
                r.CurrentApproverId = next.Id;
                r.StepEnteredAt = clock.UtcNow;
            }
            else
            {
                RequestService.EnterStep(r, ApprovalStep.Hr, null, clock.UtcNow);
                next = null;
            }

            r.Escalated = true;
            r.Version++;
            r.UpdatedAt = clock.UtcNow;
            r.Audit.Add(new AuditEntry
            {
                Action = "ESCALATED", ActorId = null, FromStatus = RequestStatus.PendingManager, ToStatus = r.Status,
                Meta = $"{oldManager?.Id}|{(next is null ? "HR" : next.Id.ToString())}", CreatedAt = clock.UtcNow
            });
            await notifications.NotifyAsync(db, r, Events.Escalated, await NotificationService.ApproversOfAsync(db, r));
            if (oldManager != null) await notifications.NotifyAsync(db, r, Events.EscalatedAway, [oldManager.Id]);
            await notifications.NotifyAsync(db, r, Events.EscalatedOwner, [r.OwnerId]);
            count++;
        }

        await db.SaveChangesAsync();
        return count;
    }
}

/// <summary>Runs the escalation job daily at 01:00 server time.</summary>
public sealed class EscalationJob(IServiceScopeFactory scopes, IClock clock, ILogger<EscalationJob> log) : BackgroundService
{
    private DateOnly? _lastRun;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _lastRun = clock.LocalNow.Hour >= 1 ? clock.Today : clock.Today.AddDays(-1);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var now = clock.LocalNow;
                if (now.Hour >= 1 && _lastRun != DateOnly.FromDateTime(now))
                {
                    _lastRun = DateOnly.FromDateTime(now);
                    using var scope = scopes.CreateScope();
                    var n = await scope.ServiceProvider.GetRequiredService<EscalationService>().RunAsync();
                    log.LogInformation("Escalation job escalated {Count} request(s)", n);
                }
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Escalation job failed");
            }
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }
}
