using System.Text.RegularExpressions;
using Eros.Web.Data;
using Eros.Web.Domain;
using Eros.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Eros.Web.Services;

public sealed class LeaveInput
{
    public LeaveType? LeaveType { get; set; }
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public bool HalfDay { get; set; }
    public string? Reason { get; set; }
    public string? ContactPhone { get; set; }
}

public sealed class OrderLineInput
{
    public int? CatalogItemId { get; set; }
    public decimal? Quantity { get; set; } = 1;
}

public sealed class OrderInput
{
    public List<OrderLineInput> Lines { get; set; } = [];
    public DeliveryLocation? Location { get; set; }
    public string? HomeAddress { get; set; }
    public DateOnly? NeededBy { get; set; }
    public string? Justification { get; set; }
}

public sealed class DocumentInput
{
    public DocumentType? DocumentType { get; set; }
    public DocumentLanguage? Language { get; set; }
    public string? AddressedTo { get; set; }
    public string? Purpose { get; set; }
    public int? Copies { get; set; } = 1;
    public bool IncludeSalary { get; set; }
}

public sealed record SaveCommand(
    int? Id, int? Version, RequestType Type,
    LeaveInput? Leave, OrderInput? Order, DocumentInput? Document,
    IReadOnlyList<FileUpload> NewFiles, IReadOnlyList<int> RemoveAttachmentIds, bool Submit);

public sealed record BulkResult(int Id, string RequestNo, bool Success, AppException? Error);

/// <summary>Request lifecycle (section 4): create, edit, submit, approve, reject, return, cancel, complete, fulfil.</summary>
public sealed partial class RequestService(
    IDbContextFactory<ErosDb> dbFactory, CurrentUser currentUser, IClock clock,
    CalendarService calendar, NotificationService notifications, FileStore files)
{
    public const int MaxBulk = 20;

    // ---------------------------------------------------------------- create / edit / submit

    public async Task<Request> SaveAsync(SaveCommand cmd)
    {
        var me = await currentUser.RequireAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var now = clock.UtcNow;
        Request r;

        if (cmd.Id is { } id)
        {
            r = await LoadAsync(db, id);
            if (r.OwnerId != me.Id) throw CanView(r, me, await WasActorAsync(db, r.Id, me.Id)) ? AppException.Forbidden() : AppException.NotFound();
            if (r.Status is not (RequestStatus.Draft or RequestStatus.Returned)) throw AppException.InvalidTransition();
            CheckVersion(r, cmd.Version);
        }
        else
        {
            if (cmd.Type == RequestType.Document && await OpenDocumentCountAsync(db, me.Id, null) >= 3)
                throw AppException.Field("documentType", "MSG-17");
            r = new Request
            {
                Type = cmd.Type,
                OwnerId = me.Id,
                Status = RequestStatus.Draft,
                RequestNo = await NextNumberAsync(db, cmd.Type, clock.Today.Year),
                CreatedAt = now,
                UpdatedAt = now,
            };
            switch (cmd.Type)
            {
                case RequestType.Leave: r.Leave = new LeaveDetail(); break;
                case RequestType.Order: r.Order = new OrderDetail(); break;
                default: r.Document = new DocumentDetail(); break;
            }
            db.Requests.Add(r);
            r.Audit.Add(new AuditEntry { Action = "CREATED", ActorId = me.Id, ToStatus = RequestStatus.Draft, CreatedAt = now });
        }

        // attachments (BR-G07)
        var removed = r.Attachments.Where(a => a.Kind == AttachmentKind.Supporting && cmd.RemoveAttachmentIds.Contains(a.Id)).ToList();
        foreach (var a in removed) r.Attachments.Remove(a);
        foreach (var f in cmd.NewFiles) FileStore.Validate(f);
        if (r.Attachments.Count(a => a.Kind == AttachmentKind.Supporting) + cmd.NewFiles.Count > FileStore.MaxFilesPerRequest)
            throw AppException.Field("attachments", "MSG-31");

        await ApplyInputAsync(db, r, cmd);

        var wasReturned = r.Status == RequestStatus.Returned;
        if (cmd.Submit)
        {
            var supportingCount = r.Attachments.Count(a => a.Kind == AttachmentKind.Supporting) + cmd.NewFiles.Count;
            var errors = await ValidateAsync(db, r, me, supportingCount, cmd.Order);
            if (errors.Count > 0) throw AppException.Validation(errors);
        }
        else if (cmd.Id is not null)
        {
            r.Audit.Add(new AuditEntry { Action = "UPDATED", ActorId = me.Id, FromStatus = r.Status, ToStatus = r.Status, CreatedAt = now });
        }

        var written = new List<string>();
        try
        {
            foreach (var f in cmd.NewFiles)
            {
                var path = files.Save(f.Content);
                written.Add(path);
                r.Attachments.Add(new Attachment
                {
                    Kind = AttachmentKind.Supporting, FileName = Path.GetFileName(f.FileName), ContentType = FileStore.NormalizeContentType(f.FileName),
                    SizeBytes = f.Content.LongLength, StoragePath = path, UploadedById = me.Id, UploadedAt = now
                });
                if (cmd.Id is not null)
                    r.Audit.Add(new AuditEntry { Action = "ATTACHMENT_ADDED", ActorId = me.Id, Comment = Path.GetFileName(f.FileName), CreatedAt = now });
            }
            foreach (var a in removed)
                r.Audit.Add(new AuditEntry { Action = "ATTACHMENT_REMOVED", ActorId = me.Id, Comment = a.FileName, CreatedAt = now });

            if (cmd.Submit)
            {
                var owner = await db.Users.FirstAsync(u => u.Id == r.OwnerId);
                var from = r.Status;
                r.SubmittedAt = now;
                r.Escalated = false;
                r.ReturnComment = null;
                await RouteFirstStepAsync(db, r, owner, now);
                AddAudit(r, wasReturned ? "RESUBMITTED" : "SUBMITTED", me.Id, from, null);
                await notifications.NotifyAsync(db, r, wasReturned ? Events.Resubmitted : Events.Submitted, await NotificationService.ApproversOfAsync(db, r));
            }

            Touch(r);
            await db.SaveChangesAsync();
        }
        catch
        {
            foreach (var p in written) files.Delete(p);
            throw;
        }

        foreach (var a in removed) files.Delete(a.StoragePath);
        return r;
    }

    /// <summary>Submits an existing DRAFT / RETURNED request with its stored data (API: POST /requests/{id}/submit).</summary>
    public Task<Request> SubmitAsync(int id, int? version) => ModifyAsync(id, version, [], [], submit: true);

    /// <summary>Adds / removes supporting attachments on an editable request, optionally submitting it.</summary>
    public async Task<Request> ModifyAsync(int id, int? version, IReadOnlyList<FileUpload> newFiles, IReadOnlyList<int> removeIds, bool submit = false)
    {
        RequestType type;
        LeaveInput? leave = null;
        OrderInput? order = null;
        DocumentInput? doc = null;
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            var r = await LoadAsync(db, id);
            type = r.Type;
            (leave, order, doc) = ToInputs(r);
        }
        return await SaveAsync(new SaveCommand(id, version, type, leave, order, doc, newFiles, removeIds, submit));
    }

    public static (LeaveInput?, OrderInput?, DocumentInput?) ToInputs(Request r) => r.Type switch
    {
        RequestType.Leave => (new LeaveInput
        {
            LeaveType = r.Leave!.LeaveType, StartDate = r.Leave.StartDate, EndDate = r.Leave.EndDate, HalfDay = r.Leave.HalfDay,
            Reason = r.Leave.Reason, ContactPhone = r.Leave.ContactPhone
        }, null, null),
        RequestType.Order => (null, new OrderInput
        {
            Lines = r.Lines.OrderBy(l => l.Id).Select(l => new OrderLineInput { CatalogItemId = l.CatalogItemId, Quantity = l.Quantity }).ToList(),
            Location = r.Order!.Location, HomeAddress = r.Order.HomeAddress, NeededBy = r.Order.NeededBy, Justification = r.Order.Justification
        }, null),
        _ => (null, null, new DocumentInput
        {
            DocumentType = r.Document!.DocumentType, Language = r.Document.Language, AddressedTo = r.Document.AddressedTo,
            Purpose = r.Document.Purpose, Copies = r.Document.Copies, IncludeSalary = r.Document.IncludeSalary
        })
    };

    /// <summary>Runs submit validation without saving (used for live form feedback).</summary>
    public async Task<List<FieldError>> ValidateDraftAsync(RequestType type, int? id, LeaveInput? leave, OrderInput? order, DocumentInput? doc, int attachmentCount)
    {
        var me = await currentUser.RequireAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var r = new Request { Id = id ?? 0, Type = type, OwnerId = me.Id, Leave = new LeaveDetail(), Order = new OrderDetail(), Document = new DocumentDetail() };
        await ApplyInputAsync(db, r, new SaveCommand(id, null, type, leave, order, doc, [], [], false));
        return await ValidateAsync(db, r, me, attachmentCount, order);
    }

    private async Task ApplyInputAsync(ErosDb db, Request r, SaveCommand cmd)
    {
        switch (r.Type)
        {
            case RequestType.Leave:
            {
                var i = cmd.Leave ?? new LeaveInput();
                var d = r.Leave!;
                d.LeaveType = i.LeaveType;
                d.StartDate = i.StartDate;
                d.EndDate = i.EndDate;
                d.HalfDay = i.HalfDay;
                d.Reason = Clean(i.Reason);
                d.ContactPhone = Clean(i.ContactPhone);
                d.WorkingDays = d.StartDate.HasValue && d.EndDate.HasValue && d.EndDate >= d.StartDate
                    ? calendar.LeaveDays(d.StartDate.Value, d.EndDate.Value, d.HalfDay && d.LeaveType == LeaveType.Annual)
                    : 0;
                break;
            }
            case RequestType.Order:
            {
                var i = cmd.Order ?? new OrderInput();
                var d = r.Order!;
                d.Location = i.Location;
                d.HomeAddress = i.Location == DeliveryLocation.Remote ? Clean(i.HomeAddress) : null;
                d.NeededBy = i.NeededBy;
                d.Justification = Clean(i.Justification);

                var ids = i.Lines.Where(l => l.CatalogItemId.HasValue).Select(l => l.CatalogItemId!.Value).ToList();
                var items = await db.CatalogItems.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id);
                r.Lines.Clear();
                foreach (var l in i.Lines.Where(l => l.CatalogItemId.HasValue && items.ContainsKey(l.CatalogItemId.Value)))
                {
                    var item = items[l.CatalogItemId!.Value];
                    var qty = l.Quantity is { } q && q == decimal.Truncate(q) && q is >= 0 and <= 1000 ? (int)q : 0;
                    r.Lines.Add(new OrderLine
                    {
                        CatalogItemId = item.Id, UnitPrice = item.UnitPrice, Quantity = qty,
                        LineTotal = OrderMath.LineTotal(item.UnitPrice, qty)
                    });
                }
                var totals = OrderMath.Totals(r.Lines.Select(l => (l.UnitPrice, l.Quantity)));
                (d.Subtotal, d.Vat, d.Total) = totals;
                break;
            }
            default:
            {
                var i = cmd.Document ?? new DocumentInput();
                var d = r.Document!;
                d.DocumentType = i.DocumentType;
                d.Language = i.Language;
                d.AddressedTo = Clean(i.AddressedTo);
                d.Purpose = Clean(i.Purpose);
                d.Copies = i.Copies ?? 0;
                d.IncludeSalary = i.DocumentType == DocumentType.SalaryCertificate && i.IncludeSalary;
                break;
            }
        }
    }

    private async Task<List<FieldError>> ValidateAsync(ErosDb db, Request r, User owner, int attachmentCount, OrderInput? orderInput) => r.Type switch
    {
        RequestType.Leave => await ValidateLeaveAsync(db, r, owner, attachmentCount),
        RequestType.Order => await ValidateOrderAsync(db, r, orderInput ?? new OrderInput()),
        _ => await ValidateDocumentAsync(db, r, owner),
    };

    private async Task<List<FieldError>> ValidateLeaveAsync(ErosDb db, Request r, User owner, int attachmentCount)
    {
        var d = r.Leave!;
        var e = new List<FieldError>();
        var today = clock.Today;
        var cal = calendar.Current;

        if (d.LeaveType is null) e.Add(new("leaveType", "MSG-04"));
        if (d.StartDate is null) e.Add(new("startDate", "MSG-04"));
        if (d.EndDate is null) e.Add(new("endDate", "MSG-04"));
        if (d.Reason?.Length > 500) e.Add(new("reason", "val.maxLength", AppException.A(("max", 500))));
        if (d.LeaveType == LeaveType.Unpaid && (d.Reason?.Length ?? 0) < 10)
            e.Add(new("reason", d.Reason is null ? "MSG-04" : "val.minLength", AppException.A(("min", 10))));
        if (d.ContactPhone != null && !PhoneRegex().IsMatch(d.ContactPhone)) e.Add(new("contactPhone", "val.phone"));
        if (d.LeaveType is null || d.StartDate is null || d.EndDate is null) return e;

        var type = d.LeaveType.Value;
        var start = d.StartDate.Value;
        var end = d.EndDate.Value;
        if (end < start) { e.Add(new("endDate", "val.endBeforeStart")); return e; }
        if (start.Year != end.Year) { e.Add(new("endDate", "MSG-09")); return e; }

        var workingDays = cal.CountWorkingDays(start, end);
        if (workingDays == 0) { e.Add(new("startDate", "MSG-10")); return e; }

        if (d.HalfDay && !(type == LeaveType.Annual && start == end && cal.IsWorkingDay(start)))
            e.Add(new("halfDay", "MSG-30"));

        if (type is LeaveType.Annual or LeaveType.Unpaid && start < today)
            e.Add(new("startDate", "val.startPast"));
        if (type == LeaveType.Sick && start < today.AddDays(-7))
            e.Add(new("startDate", "MSG-07"));
        if (type == LeaveType.Annual && d.WorkingDays > 2 && start < cal.AddWorkingDays(today, 3))
            e.Add(new("startDate", "MSG-06"));
        if (type == LeaveType.Sick && workingDays > 1 && attachmentCount == 0)
            e.Add(new("attachments", "MSG-08"));

        var exclude = r.Id == 0 ? (int?)null : r.Id;
        var balance = await LeaveBalanceService.GetAsync(db, owner.Id, start.Year, type, exclude);
        if (type == LeaveType.Unpaid)
        {
            if (d.WorkingDays > 30) e.Add(new("endDate", "MSG-29"));
            else if (d.WorkingDays > balance.Available) e.Add(new("endDate", "val.unpaidYearLimit"));
        }
        else if (d.WorkingDays > balance.Available)
        {
            e.Add(new("days", "MSG-05", AppException.A(("leaveType", new LocKey($"LeaveType.{type}")), ("available", balance.Available))));
        }

        // BR-L11 overlap with pending / approved leave of the same owner
        var overlapping = await db.Requests.AsNoTracking()
            .Where(x => x.OwnerId == owner.Id && x.Type == RequestType.Leave && x.Id != r.Id
                        && (x.Status == RequestStatus.PendingManager || x.Status == RequestStatus.PendingHr || x.Status == RequestStatus.Approved)
                        && x.Leave!.StartDate <= end && x.Leave.EndDate >= start)
            .Select(x => x.RequestNo).FirstOrDefaultAsync();
        if (overlapping != null) e.Add(new("startDate", "val.leaveOverlap", AppException.A(("no", overlapping))));

        return e;
    }

    /// <summary>The raw input is used for line-level checks (unknown items, non-integer quantities, duplicates).</summary>
    private async Task<List<FieldError>> ValidateOrderAsync(ErosDb db, Request r, OrderInput input)
    {
        var d = r.Order!;
        var e = new List<FieldError>();
        var today = clock.Today;

        var ids = input.Lines.Where(l => l.CatalogItemId.HasValue).Select(l => l.CatalogItemId!.Value).ToList();
        var items = await db.CatalogItems.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id);
        var seen = new HashSet<int>();
        for (var idx = 0; idx < input.Lines.Count; idx++)
        {
            var l = input.Lines[idx];
            if (l.CatalogItemId is null) { e.Add(new($"lines[{idx}].item", "MSG-04")); continue; }
            if (!items.TryGetValue(l.CatalogItemId.Value, out var item) || !item.Active)
            {
                e.Add(new($"lines[{idx}].item", "val.itemInactive"));
                continue;
            }
            if (!seen.Add(item.Id)) e.Add(new($"lines[{idx}].item", "MSG-33"));
            if (l.Quantity is not { } q || q != decimal.Truncate(q) || q < 1 || q > item.MaxPerOrder)
                e.Add(new($"lines[{idx}].quantity", "MSG-13", AppException.A(("max", item.MaxPerOrder))));
        }
        if (input.Lines.Count == 0) e.Add(new("lines", "MSG-32"));
        if (input.Lines.Count > OrderMath.MaxLines) e.Add(new("lines", "val.maxLines", AppException.A(("max", OrderMath.MaxLines))));

        if (d.Total > OrderMath.MaxTotal) e.Add(new("total", "MSG-14"));

        if (d.Location is null) e.Add(new("location", "MSG-04"));
        else if (d.Location == DeliveryLocation.Remote)
        {
            if (d.HomeAddress is null) e.Add(new("homeAddress", "MSG-04"));
            else if (d.HomeAddress.Length is < 10 or > 200) e.Add(new("homeAddress", "val.lengthRange", AppException.A(("min", 10), ("max", 200))));
        }

        if (d.NeededBy is null) e.Add(new("neededBy", "MSG-04"));
        else if (d.NeededBy < calendar.Current.AddWorkingDays(today, 5)) e.Add(new("neededBy", "MSG-16"));

        if (d.Justification?.Length > 1000) e.Add(new("justification", "val.maxLength", AppException.A(("max", 1000))));
        else if (d.Total > OrderMath.JustificationThreshold && (d.Justification?.Length ?? 0) < 20) e.Add(new("justification", "MSG-15"));

        return e;
    }

    private async Task<List<FieldError>> ValidateDocumentAsync(ErosDb db, Request r, User owner)
    {
        var d = r.Document!;
        var e = new List<FieldError>();
        if (d.DocumentType is null) e.Add(new("documentType", "MSG-04"));
        if (d.Language is null) e.Add(new("language", "MSG-04"));
        if (d.DocumentType == DocumentType.SalaryCertificate && owner.HireDate.AddMonths(3) > clock.Today)
            e.Add(new("documentType", "MSG-18"));
        if (d.DocumentType == DocumentType.EmbassyLetter && d.AddressedTo is null) e.Add(new("addressedTo", "MSG-04"));
        if (d.AddressedTo?.Length > 100) e.Add(new("addressedTo", "val.maxLength", AppException.A(("max", 100))));
        if (d.Purpose?.Length > 250) e.Add(new("purpose", "val.maxLength", AppException.A(("max", 250))));
        if (d.Copies is < 1 or > 3) e.Add(new("copies", "val.range", AppException.A(("min", 1), ("max", 3))));
        if (await OpenDocumentCountAsync(db, owner.Id, r.Id == 0 ? null : r.Id) >= 3) e.Add(new("documentType", "MSG-17"));
        return e;
    }

    private static Task<int> OpenDocumentCountAsync(ErosDb db, int ownerId, int? excludeId) =>
        db.Requests.CountAsync(x => x.OwnerId == ownerId && x.Type == RequestType.Document
                                    && Statuses.Open.Contains(x.Status) && (excludeId == null || x.Id != excludeId));

    // ---------------------------------------------------------------- routing

    /// <summary>BR-R01, BR-R02, BR-R05. Employees without a manager follow BR-R02 as well.</summary>
    private static async Task RouteFirstStepAsync(ErosDb db, Request r, User owner, DateTime now)
    {
        if (r.Type == RequestType.Document) { EnterStep(r, ApprovalStep.Hr, null, now); return; }

        var manager = owner.ManagerId is { } mid ? await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == mid) : null;
        if (manager is { Status: UserStatus.Active } && manager.Id != owner.Id)
            EnterStep(r, ApprovalStep.Manager, manager.Id, now);
        else
            EnterStep(r, r.Type == RequestType.Leave ? ApprovalStep.Hr : ApprovalStep.Admin, null, now);
    }

    internal static void EnterStep(Request r, ApprovalStep step, int? approverId, DateTime now)
    {
        r.CurrentStep = step;
        r.CurrentApproverId = approverId;
        r.Status = step switch
        {
            ApprovalStep.Manager => RequestStatus.PendingManager,
            ApprovalStep.Hr => RequestStatus.PendingHr,
            ApprovalStep.Admin => RequestStatus.PendingAdmin,
            _ => r.Status
        };
        r.StepEnteredAt = now;
    }

    private void SetFinal(Request r, RequestStatus status)
    {
        r.Status = status;
        r.CurrentStep = ApprovalStep.None;
        r.CurrentApproverId = null;
        r.FinalDecisionAt = clock.UtcNow;
    }

    /// <summary>BR-R03 / BR-R04: the status after an approval at the current step.</summary>
    internal static ApprovalStep NextStepAfterApproval(Request r) => (r.Type, r.CurrentStep) switch
    {
        (RequestType.Leave, ApprovalStep.Manager) when NeedsHr(r.Leave!) => ApprovalStep.Hr,
        (RequestType.Order, ApprovalStep.Manager or ApprovalStep.Hr) when OrderMath.NeedsAdmin(r.Order!.Total) => ApprovalStep.Admin,
        _ => ApprovalStep.None
    };

    internal static bool NeedsHr(LeaveDetail l) =>
        l.LeaveType is LeaveType.Sick or LeaveType.Unpaid || (l.LeaveType == LeaveType.Annual && l.WorkingDays > 10);

    // ---------------------------------------------------------------- approver actions

    public static bool CanAct(Request r, User me) =>
        r.OwnerId != me.Id && me.Status == UserStatus.Active && r.CurrentStep switch
        {
            ApprovalStep.Manager => r.Status == RequestStatus.PendingManager && r.CurrentApproverId == me.Id,
            ApprovalStep.Hr => r.Status == RequestStatus.PendingHr && me.Role == Role.HrOfficer,
            ApprovalStep.Admin => r.Status == RequestStatus.PendingAdmin && me.Role == Role.Admin,
            _ => false
        };

    public static bool CanView(Request r, User me, bool wasActor)
    {
        if (r.OwnerId == me.Id) return true;
        if (r.Status == RequestStatus.Draft) return false;
        return me.Role is Role.Admin or Role.HrOfficer || CanAct(r, me) || wasActor;
    }

    public async Task<Request> ApproveAsync(int id, int? version, string? comment)
    {
        var me = await currentUser.RequireAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var r = await LoadForActionAsync(db, id, me, version);
        if (r.Type == RequestType.Document) throw AppException.InvalidTransition();
        comment = Clean(comment);
        if (comment?.Length > 500) throw AppException.Field("comment", "val.maxLength", ("max", 500));

        var from = r.Status;
        var next = NextStepAfterApproval(r);
        if (next == ApprovalStep.None)
        {
            SetFinal(r, RequestStatus.Approved);
            AddAudit(r, "APPROVED", me.Id, from, comment);
            await notifications.NotifyAsync(db, r, Events.Approved, [r.OwnerId]);
        }
        else
        {
            EnterStep(r, next, null, clock.UtcNow);
            AddAudit(r, "APPROVED", me.Id, from, comment);
            await notifications.NotifyAsync(db, r, Events.StepApproved, [r.OwnerId]);
            await notifications.NotifyAsync(db, r, Events.WaitingApproval, await NotificationService.ApproversOfAsync(db, r));
        }
        await SaveAsync(db, r);
        return r;
    }

    /// <summary>Dispatches an approver action by name (approve / reject / return).</summary>
    public Task<Request> ApproveOrDecideAsync(string action, int id, int? version, string? comment) => action switch
    {
        Actions.Approve => ApproveAsync(id, version, comment),
        Actions.Reject => RejectAsync(id, version, comment),
        Actions.Return => ReturnAsync(id, version, comment),
        _ => throw AppException.InvalidTransition()
    };

    public async Task<Request> RejectAsync(int id, int? version, string? comment) => await DecideAsync(id, version, comment, reject: true);

    public async Task<Request> ReturnAsync(int id, int? version, string? comment) => await DecideAsync(id, version, comment, reject: false);

    private async Task<Request> DecideAsync(int id, int? version, string? comment, bool reject)
    {
        var me = await currentUser.RequireAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var r = await LoadForActionAsync(db, id, me, version);
        comment = Clean(comment);
        if (comment is null || comment.Length < 10) throw AppException.Field("comment", "MSG-19");
        if (comment.Length > 500) throw AppException.Field("comment", "val.maxLength", ("max", 500));

        var from = r.Status;
        if (reject)
        {
            SetFinal(r, RequestStatus.Rejected);
            AddAudit(r, "REJECTED", me.Id, from, comment);
            await notifications.NotifyAsync(db, r, Events.Rejected, [r.OwnerId]);
        }
        else
        {
            r.Status = RequestStatus.Returned;
            r.CurrentStep = ApprovalStep.None;
            r.CurrentApproverId = null;
            r.ReturnComment = comment;
            AddAudit(r, "RETURNED", me.Id, from, comment);
            await notifications.NotifyAsync(db, r, Events.Returned, [r.OwnerId]);
        }
        await SaveAsync(db, r);
        return r;
    }

    public async Task<IReadOnlyList<BulkResult>> BulkApproveAsync(IReadOnlyList<(int Id, int? Version)> items)
    {
        var me = await currentUser.RequireAsync();
        if (me.Role != Role.Manager) throw AppException.Forbidden();
        if (items.Count == 0) throw AppException.Rule("val.selectAtLeastOne");
        if (items.Count > MaxBulk) throw AppException.Rule("MSG-23");

        var results = new List<BulkResult>();
        foreach (var (id, version) in items)
        {
            string no;
            await using (var db = await dbFactory.CreateDbContextAsync())
                no = await db.Requests.Where(r => r.Id == id).Select(r => r.RequestNo).FirstOrDefaultAsync() ?? $"#{id}";
            try
            {
                await using (var db = await dbFactory.CreateDbContextAsync())
                {
                    var type = await db.Requests.Where(r => r.Id == id).Select(r => (RequestType?)r.Type).FirstOrDefaultAsync();
                    if (type != RequestType.Leave) throw AppException.Rule("val.bulkLeaveOnly");
                }
                await ApproveAsync(id, version, null);
                results.Add(new BulkResult(id, no, true, null));
            }
            catch (AppException ex)
            {
                results.Add(new BulkResult(id, no, false, ex));
            }
        }
        return results;
    }

    // ---------------------------------------------------------------- owner actions

    public async Task<Request> CancelAsync(int id, int? version, string? reason)
    {
        var me = await currentUser.RequireAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var r = await LoadAsync(db, id);
        if (r.OwnerId != me.Id) throw CanView(r, me, await WasActorAsync(db, id, me.Id)) ? AppException.Forbidden() : AppException.NotFound();
        CheckVersion(r, version);
        reason = Clean(reason);
        if (reason?.Length > 250) throw AppException.Field("reason", "val.maxLength", ("max", 250));
        if (!CanCancel(r, clock.Today)) throw AppException.InvalidTransition();

        var approvers = Statuses.IsPending(r.Status) ? await NotificationService.ApproversOfAsync(db, r) : [];
        var from = r.Status;
        SetFinal(r, RequestStatus.Cancelled);
        if (r.Leave != null) r.Leave.CancelReason = reason;
        AddAudit(r, "CANCELLED", me.Id, from, reason);
        await notifications.NotifyAsync(db, r, Events.Cancelled, approvers, email: false);
        await SaveAsync(db, r);
        return r;
    }

    /// <summary>BR-G08, BR-L10.</summary>
    public static bool CanCancel(Request r, DateOnly today) =>
        Statuses.IsPending(r.Status) || r.Status == RequestStatus.Returned
        || (r.Status == RequestStatus.Approved && r.Type == RequestType.Leave && r.Leave?.StartDate > today);

    public async Task DeleteAsync(int id)
    {
        var me = await currentUser.RequireAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var r = await LoadAsync(db, id);
        if (r.OwnerId != me.Id) throw AppException.NotFound();
        if (r.Status != RequestStatus.Draft) throw AppException.InvalidTransition();
        var paths = r.Attachments.Select(a => a.StoragePath).ToList();
        db.Requests.Remove(r);
        await db.SaveChangesAsync();
        foreach (var p in paths) files.Delete(p);
    }

    // ---------------------------------------------------------------- HR / Admin fulfilment

    public async Task<Request> CompleteAsync(int id, int? version, FileUpload? pdf)
    {
        var me = await currentUser.RequireAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var r = await LoadForActionAsync(db, id, me, version);
        if (r.Type != RequestType.Document || r.Status != RequestStatus.PendingHr) throw AppException.InvalidTransition();
        if (pdf is null) throw AppException.Field("file", "MSG-04");
        FileStore.Validate(pdf, pdfOnly: true);

        var path = files.Save(pdf.Content);
        try
        {
            r.Attachments.Add(new Attachment
            {
                Kind = AttachmentKind.IssuedDocument, FileName = Path.GetFileName(pdf.FileName), ContentType = "application/pdf",
                SizeBytes = pdf.Content.LongLength, StoragePath = path, UploadedById = me.Id, UploadedAt = clock.UtcNow
            });
            var from = r.Status;
            SetFinal(r, RequestStatus.Completed);
            AddAudit(r, "COMPLETED", me.Id, from, null);
            await notifications.NotifyAsync(db, r, Events.Completed, [r.OwnerId]);
            await SaveAsync(db, r);
        }
        catch
        {
            files.Delete(path);
            throw;
        }
        return r;
    }

    public async Task<Request> MarkOrderedAsync(int id, int? version, string? supplierRef)
    {
        var (db, r, me) = await LoadForFulfilmentAsync(id, version, RequestStatus.Approved);
        await using (db)
        {
            supplierRef = Clean(supplierRef);
            if (supplierRef is null) throw AppException.Field("supplierRef", "MSG-04");
            if (supplierRef.Length > 50) throw AppException.Field("supplierRef", "val.maxLength", ("max", 50));
            r.Order!.SupplierRef = supplierRef;
            r.Status = RequestStatus.Ordered;
            AddAudit(r, "ORDERED", me.Id, RequestStatus.Approved, supplierRef);
            await notifications.NotifyAsync(db, r, Events.Ordered, [r.OwnerId]);
            await SaveAsync(db, r);
            return r;
        }
    }

    public async Task<Request> MarkDeliveredAsync(int id, int? version, DateOnly? deliveryDate)
    {
        var (db, r, me) = await LoadForFulfilmentAsync(id, version, RequestStatus.Ordered);
        await using (db)
        {
            if (deliveryDate is null) throw AppException.Field("deliveryDate", "MSG-04");
            if (deliveryDate > clock.Today) throw AppException.Field("deliveryDate", "val.dateInFuture");
            r.Order!.DeliveryDate = deliveryDate;
            r.Status = RequestStatus.Delivered;
            AddAudit(r, "DELIVERED", me.Id, RequestStatus.Ordered, null);
            await notifications.NotifyAsync(db, r, Events.Delivered, [r.OwnerId]);
            await SaveAsync(db, r);
            return r;
        }
    }

    private async Task<(ErosDb, Request, User)> LoadForFulfilmentAsync(int id, int? version, RequestStatus expected)
    {
        var me = await currentUser.RequireAsync();
        var db = await dbFactory.CreateDbContextAsync();
        try
        {
            if (me.Role != Role.Admin) throw AppException.Forbidden();
            var r = await LoadAsync(db, id);
            CheckVersion(r, version);
            if (r.Type != RequestType.Order || r.Status != expected) throw AppException.InvalidTransition();
            return (db, r, me);
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }

    // ---------------------------------------------------------------- helpers

    internal static async Task<Request> LoadAsync(ErosDb db, int id) =>
        await db.Requests
            .Include(r => r.Owner)
            .Include(r => r.Leave)
            .Include(r => r.Order)
            .Include(r => r.Document)
            .Include(r => r.Lines)
            .Include(r => r.Attachments)
            .AsSplitQuery()
            .FirstOrDefaultAsync(r => r.Id == id) ?? throw AppException.NotFound();

    private static async Task<Request> LoadForActionAsync(ErosDb db, int id, User me, int? version)
    {
        var r = await LoadAsync(db, id);
        if (!CanAct(r, me))
        {
            if (!CanView(r, me, await WasActorAsync(db, id, me.Id))) throw AppException.NotFound();
            if (r.OwnerId == me.Id || !Statuses.IsPending(r.Status)) throw AppException.InvalidTransition();
            throw AppException.Forbidden();
        }
        CheckVersion(r, version);
        return r;
    }

    internal static Task<bool> WasActorAsync(ErosDb db, int requestId, int userId) =>
        db.AuditEntries.AnyAsync(a => a.RequestId == requestId && a.ActorId == userId);

    private static void CheckVersion(Request r, int? version)
    {
        if (version.HasValue && version.Value != r.Version) throw AppException.Stale();
    }

    private void AddAudit(Request r, string action, int? actorId, RequestStatus from, string? comment) =>
        r.Audit.Add(new AuditEntry { Action = action, ActorId = actorId, FromStatus = from, ToStatus = r.Status, Comment = comment, CreatedAt = clock.UtcNow });

    private void Touch(Request r)
    {
        r.UpdatedAt = clock.UtcNow;
        if (r.Id != 0) r.Version++;
    }

    /// <summary>Persists a status change atomically; a concurrent update surfaces as MSG-22 (BR-G05, NFR-10).</summary>
    private async Task SaveAsync(ErosDb db, Request r)
    {
        Touch(r);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { throw AppException.Stale(); }
    }

    private static async Task<string> NextNumberAsync(ErosDb db, RequestType type, int year)
    {
        var prefix = type switch { RequestType.Leave => "LV", RequestType.Order => "PO", _ => "DOC" };
        var seq = await db.Sequences.FindAsync(prefix, year);
        if (seq is null) db.Sequences.Add(seq = new NumberSequence { Prefix = prefix, Year = year });
        seq.Last++;
        return $"{prefix}-{year}-{seq.Last:00000}";
    }

    internal static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    [GeneratedRegex(@"^01[0125][0-9]{8}$")]
    private static partial Regex PhoneRegex();
}
