using System.Text;
using Eros.Web.Data;
using Eros.Web.Domain;
using Eros.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Eros.Web.Services;

public sealed class RequestQuery
{
    public string Scope { get; set; } = "mine";
    public List<RequestType> Types { get; set; } = [];
    public List<RequestStatus> Statuses { get; set; } = [];
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public string? Q { get; set; }
    public int? DepartmentId { get; set; }
    public string? Employee { get; set; }
    public string Sort { get; set; } = "submittedAt";
    public bool Desc { get; set; } = true;
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 10;
}

public sealed record RequestRow(
    int Id, string RequestNo, RequestType Type, RequestStatus Status, ApprovalStep Step, int Version,
    int OwnerId, string OwnerNameEn, string? OwnerNameAr, string OwnerEmployeeNo, string DepartmentEn, string DepartmentAr,
    string? ApproverNameEn, string? ApproverNameAr,
    DateTime CreatedAt, DateTime? SubmittedAt, DateTime? StepEnteredAt, DateTime? FinalDecisionAt,
    LeaveType? LeaveType, DateOnly? StartDate, DateOnly? EndDate, bool HalfDay, decimal Days,
    decimal Total, int ItemCount, DocumentType? DocumentType, DocumentLanguage? DocumentLanguage);

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);

public sealed record AuditView(int Id, string Action, string? ActorEn, string? ActorAr, RequestStatus? From, RequestStatus? To, string? Comment,
    string? MetaFromEn, string? MetaFromAr, string? MetaToEn, string? MetaToAr, DateTime CreatedAt);

public sealed record RequestDetails(Request Request, IReadOnlyList<AuditView> Audit, IReadOnlySet<string> Actions, bool CanDownloadIssued);

public sealed record DashboardData(int Open, int Approved, int Closed, IReadOnlyList<RequestRow> Latest, int? WaitingCount, IReadOnlyList<RequestRow> Oldest);

public static class Actions
{
    public const string Edit = "edit", Submit = "submit", Delete = "delete", Cancel = "cancel",
        Approve = "approve", Reject = "reject", Return = "return", Complete = "complete",
        MarkOrdered = "markOrdered", MarkDelivered = "markDelivered";
}

/// <summary>Read side: lists (US-020, US-021, US-015), details (US-022), export, dashboard (US-027), downloads.</summary>
public sealed class RequestQueryService(IDbContextFactory<ErosDb> dbFactory, CurrentUser currentUser, IClock clock, Translations translations, FileStore files)
{
    public const int ExportLimit = 5000;
    public static readonly int[] PageSizes = [10, 25, 50];

    public async Task<PagedResult<RequestRow>> ListAsync(RequestQuery q)
    {
        var me = await currentUser.RequireAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var query = Filter(db, q, me);
        var total = await query.CountAsync();
        var pageSize = PageSizes.Contains(q.PageSize) ? q.PageSize : 10;
        var page = Math.Max(1, q.Page);
        var items = await Sort(query, q).Skip((page - 1) * pageSize).Take(pageSize).Select(Projection).ToListAsync();
        return new PagedResult<RequestRow>(items, page, pageSize, total);
    }

    public async Task<int> CountWaitingAsync()
    {
        var me = await currentUser.RequireAsync(touch: false);
        await using var db = await dbFactory.CreateDbContextAsync();
        return await Filter(db, new RequestQuery { Scope = "approvals" }, me).CountAsync();
    }

    private IQueryable<Request> Filter(ErosDb db, RequestQuery q, User me)
    {
        if (q.From.HasValue && q.To.HasValue && q.From > q.To) throw AppException.Field("from", "val.fromAfterTo");

        IQueryable<Request> query = db.Requests.AsNoTracking();
        var isHr = me.Role == Role.HrOfficer;
        var isAdmin = me.Role == Role.Admin;
        switch (q.Scope)
        {
            case "approvals":
                query = query.Where(r => r.OwnerId != me.Id &&
                    ((r.Status == RequestStatus.PendingManager && r.CurrentApproverId == me.Id)
                     || (isHr && r.Status == RequestStatus.PendingHr)
                     || (isAdmin && r.Status == RequestStatus.PendingAdmin)));
                break;
            case "all":
                // US-021: HR and Admin see non-draft requests of all departments.
                if (!isHr && !isAdmin) throw AppException.Forbidden();
                query = query.Where(r => r.Status != RequestStatus.Draft);
                break;
            default:
                query = query.Where(r => r.OwnerId == me.Id);
                break;
        }

        if (q.Types.Count > 0) query = query.Where(r => q.Types.Contains(r.Type));
        if (q.Statuses.Count > 0) query = query.Where(r => q.Statuses.Contains(r.Status));
        if (q.From.HasValue)
        {
            var fromUtc = clock.StartOfLocalDayUtc(q.From.Value);
            query = query.Where(r => r.SubmittedAt >= fromUtc);
        }
        if (q.To.HasValue)
        {
            var toUtc = clock.StartOfLocalDayUtc(q.To.Value.AddDays(1));
            query = query.Where(r => r.SubmittedAt < toUtc);
        }
        if (!string.IsNullOrWhiteSpace(q.Q))
        {
            var term = q.Q.Trim().ToUpperInvariant();
            query = query.Where(r => r.RequestNo.Contains(term));
        }
        if (q.DepartmentId.HasValue) query = query.Where(r => r.Owner!.DepartmentId == q.DepartmentId);
        if (!string.IsNullOrWhiteSpace(q.Employee))
        {
            var e = q.Employee.Trim().ToLower();
            query = query.Where(r => r.Owner!.NameEn.ToLower().Contains(e) || (r.Owner.NameAr != null && r.Owner.NameAr.Contains(e))
                                     || r.Owner.EmployeeNo.ToLower().Contains(e));
        }
        return query;
    }

    private static IQueryable<Request> Sort(IQueryable<Request> q, RequestQuery p) => (p.Sort, p.Desc) switch
    {
        ("requestNo", false) => q.OrderBy(r => r.RequestNo),
        ("requestNo", true) => q.OrderByDescending(r => r.RequestNo),
        ("status", false) => q.OrderBy(r => r.Status).ThenByDescending(r => r.Id),
        ("status", true) => q.OrderByDescending(r => r.Status).ThenByDescending(r => r.Id),
        ("waiting", _) => q.OrderBy(r => r.StepEnteredAt).ThenBy(r => r.Id),
        (_, false) => q.OrderBy(r => r.SubmittedAt == null).ThenBy(r => r.SubmittedAt).ThenBy(r => r.Id),
        _ => q.OrderBy(r => r.SubmittedAt == null).ThenByDescending(r => r.SubmittedAt).ThenByDescending(r => r.Id),
    };

    private static readonly System.Linq.Expressions.Expression<Func<Request, RequestRow>> Projection = r => new RequestRow(
        r.Id, r.RequestNo, r.Type, r.Status, r.CurrentStep, r.Version,
        r.OwnerId, r.Owner!.NameEn, r.Owner.NameAr, r.Owner.EmployeeNo, r.Owner.Department!.NameEn, r.Owner.Department.NameAr,
        r.CurrentApprover != null ? r.CurrentApprover.NameEn : null, r.CurrentApprover != null ? r.CurrentApprover.NameAr : null,
        r.CreatedAt, r.SubmittedAt, r.StepEnteredAt, r.FinalDecisionAt,
        r.Leave != null ? r.Leave.LeaveType : null, r.Leave != null ? r.Leave.StartDate : null, r.Leave != null ? r.Leave.EndDate : null,
        r.Leave != null && r.Leave.HalfDay, r.Leave != null ? r.Leave.WorkingDays : 0m,
        r.Order != null ? r.Order.Total : 0m, r.Lines.Count,
        r.Document != null ? r.Document.DocumentType : null, r.Document != null ? r.Document.Language : null);

    // ---------------------------------------------------------------- details

    public async Task<RequestDetails> GetAsync(int id)
    {
        var me = await currentUser.RequireAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var r = await db.Requests.AsNoTracking()
            .Include(x => x.Owner!).ThenInclude(o => o.Department)
            .Include(x => x.CurrentApprover)
            .Include(x => x.Leave).Include(x => x.Order).Include(x => x.Document)
            .Include(x => x.Lines).ThenInclude(l => l.CatalogItem)
            .Include(x => x.Attachments)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id) ?? throw AppException.NotFound();

        var wasActor = await RequestService.WasActorAsync(db, id, me.Id);
        if (!RequestService.CanView(r, me, wasActor)) throw AppException.Forbidden();

        var audit = await db.AuditEntries.AsNoTracking().Include(a => a.Actor)
            .Where(a => a.RequestId == id).OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).ToListAsync();
        var metaIds = audit.Where(a => a.Meta != null)
            .SelectMany(a => a.Meta!.Split('|')).Where(s => int.TryParse(s, out _)).Select(int.Parse).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => metaIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => (u.NameEn, u.NameAr));
        (string? En, string? Ar) Name(string? part) => int.TryParse(part, out var uid) && names.TryGetValue(uid, out var n) ? (n.NameEn, n.NameAr) : (null, null);

        var views = audit.Select(a =>
        {
            var parts = a.Meta?.Split('|') ?? [];
            var f = Name(parts.ElementAtOrDefault(0));
            var t = Name(parts.ElementAtOrDefault(1));
            return new AuditView(a.Id, a.Action, a.Actor?.NameEn, a.Actor?.NameAr, a.FromStatus, a.ToStatus, a.Comment, f.En, f.Ar, t.En, t.Ar, a.CreatedAt);
        }).ToList();

        var canDownloadIssued = r.OwnerId == me.Id || me.Role is Role.HrOfficer or Role.Admin;
        return new RequestDetails(r, views, AllowedActions(r, me, clock.Today), canDownloadIssued);
    }

    public static HashSet<string> AllowedActions(Request r, User me, DateOnly today)
    {
        var a = new HashSet<string>();
        var owner = r.OwnerId == me.Id;
        if (owner && r.Status is RequestStatus.Draft or RequestStatus.Returned) { a.Add(Actions.Edit); a.Add(Actions.Submit); }
        if (owner && r.Status == RequestStatus.Draft) a.Add(Actions.Delete);
        if (owner && RequestService.CanCancel(r, today)) a.Add(Actions.Cancel);
        if (RequestService.CanAct(r, me))
        {
            if (r.Type == RequestType.Document) a.Add(Actions.Complete);
            else a.Add(Actions.Approve);
            a.Add(Actions.Reject);
            a.Add(Actions.Return);
        }
        if (me.Role == Role.Admin && r.Type == RequestType.Order)
        {
            if (r.Status == RequestStatus.Approved) a.Add(Actions.MarkOrdered);
            if (r.Status == RequestStatus.Ordered) a.Add(Actions.MarkDelivered);
        }
        return a;
    }

    public async Task<(Attachment Attachment, Stream Content)> OpenAttachmentAsync(int attachmentId)
    {
        var me = await currentUser.RequireAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var att = await db.Attachments.AsNoTracking().Include(a => a.Request).FirstOrDefaultAsync(a => a.Id == attachmentId)
                  ?? throw AppException.NotFound();
        var r = att.Request!;
        if (!RequestService.CanView(r, me, await RequestService.WasActorAsync(db, r.Id, me.Id))) throw AppException.Forbidden();
        if (att.Kind == AttachmentKind.IssuedDocument && r.OwnerId != me.Id && me.Role is not (Role.HrOfficer or Role.Admin))
            throw AppException.Forbidden();
        return (att, files.Open(att.StoragePath));
    }

    // ---------------------------------------------------------------- export (US-021)

    public async Task<byte[]> ExportCsvAsync(RequestQuery q, string lang)
    {
        var me = await currentUser.RequireAsync();
        if (me.Role is not (Role.HrOfficer or Role.Admin)) throw AppException.Forbidden();
        q.Scope = "all";
        await using var db = await dbFactory.CreateDbContextAsync();
        var query = Filter(db, q, me);
        if (await query.CountAsync() > ExportLimit) throw AppException.Rule("val.exportTooMany", ("max", ExportLimit));
        var rows = await Sort(query, q).Select(Projection).ToListAsync();

        string T(string key) => translations.Get(lang, key);
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', new[]
        {
            "col.requestNo", "col.type", "col.employeeNo", "col.employeeName", "col.department", "col.status",
            "col.submittedOn", "col.finalDecisionOn", "col.daysOrTotal"
        }.Select(k => Csv(T(k)))));
        var inv = Loc.Inv;
        foreach (var r in rows)
        {
            var amount = r.Type switch
            {
                RequestType.Leave => r.Days.ToString("0.##", inv),
                RequestType.Order => r.Total.ToString("0.00", inv),
                _ => ""
            };
            sb.AppendLine(string.Join(',', new[]
            {
                r.RequestNo, T($"RequestType.{r.Type}"), r.OwnerEmployeeNo,
                lang == "ar" && !string.IsNullOrWhiteSpace(r.OwnerNameAr) ? r.OwnerNameAr! : r.OwnerNameEn,
                lang == "ar" ? r.DepartmentAr : r.DepartmentEn,
                T($"RequestStatus.{r.Status}"),
                r.SubmittedAt.HasValue ? clock.ToLocal(r.SubmittedAt.Value).ToString("dd/MM/yyyy", inv) : "",
                r.FinalDecisionAt.HasValue ? clock.ToLocal(r.FinalDecisionAt.Value).ToString("dd/MM/yyyy", inv) : "",
                amount
            }.Select(Csv)));
        }
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
    }

    /// <summary>Quotes a CSV cell and neutralises formula injection (AC-021-05).</summary>
    public static string Csv(string? value)
    {
        value ??= "";
        if (value.Length > 0 && "=+-@".Contains(value[0])) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    // ---------------------------------------------------------------- dashboard (US-027)

    public async Task<DashboardData> DashboardAsync()
    {
        var me = await currentUser.RequireAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var yearStart = clock.StartOfLocalDayUtc(new DateOnly(clock.Today.Year, 1, 1));
        var mine = await db.Requests.AsNoTracking().Where(r => r.OwnerId == me.Id && r.CreatedAt >= yearStart)
            .Select(r => r.Status).ToListAsync();
        var open = mine.Count(s => Statuses.Open.Contains(s));
        var approved = mine.Count(s => s is RequestStatus.Approved or RequestStatus.Ordered or RequestStatus.Delivered or RequestStatus.Completed);
        var closed = mine.Count(s => s is RequestStatus.Rejected or RequestStatus.Cancelled);

        var latest = await Sort(db.Requests.AsNoTracking().Where(r => r.OwnerId == me.Id), new RequestQuery())
            .Take(5).Select(Projection).ToListAsync();

        int? waiting = null;
        IReadOnlyList<RequestRow> oldest = [];
        if (me.Role != Role.Employee)
        {
            var inbox = Filter(db, new RequestQuery { Scope = "approvals" }, me);
            waiting = await inbox.CountAsync();
            oldest = await inbox.OrderBy(r => r.StepEnteredAt).ThenBy(r => r.Id).Take(5).Select(Projection).ToListAsync();
        }
        return new DashboardData(open, approved, closed, latest, waiting, oldest);
    }
}
