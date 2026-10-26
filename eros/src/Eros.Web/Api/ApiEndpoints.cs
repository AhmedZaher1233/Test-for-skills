using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Eros.Web.Data;
using Eros.Web.Domain;
using Eros.Web.Infrastructure;
using Eros.Web.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Eros.Web.Api;

public static class ApiEndpoints
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper) }
    };

    public static void MapErosApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1").DisableAntiforgery().AddEndpointFilter(ApiContextFilter);

        MapAuth(api);
        MapRequests(api.MapGroup("").RequireAuthorization());
        MapReference(api.MapGroup("").RequireAuthorization());
        MapAdmin(api.MapGroup("").RequireAuthorization());
        if (!app.Environment.IsProduction()) MapDev(api);
    }

    /// <summary>Binds the caller, language and CSRF protection for every API call.</summary>
    private static async ValueTask<object?> ApiContextFilter(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var http = ctx.HttpContext;
        var sp = http.RequestServices;
        sp.GetRequiredService<CurrentUser>().SetPrincipal(http.User);
        sp.GetRequiredService<Loc>().Init(ApiLanguage(http));

        var path = http.Request.Path.Value ?? "";
        var unsafeMethod = !HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method);
        var exempt = path.EndsWith("/auth/login", StringComparison.OrdinalIgnoreCase) || path.Contains("/dev/", StringComparison.OrdinalIgnoreCase);
        if (unsafeMethod && !exempt)
        {
            try { await sp.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { throw new AppException("CSRF_INVALID", 403, "err.csrf"); }
        }
        return await next(ctx);
    }

    public static string ApiLanguage(HttpContext http) =>
        http.Request.Headers.AcceptLanguage.ToString().StartsWith("ar", StringComparison.OrdinalIgnoreCase) ? "ar" : "en";

    // ================================================================ auth

    private static void MapAuth(RouteGroupBuilder g)
    {
        g.MapPost("/auth/login", async (LoginBody body, HttpContext http, AuthService auth) =>
        {
            var (user, sid) = await auth.LoginAsync(body.Email, body.Password);
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, AuthService.CreatePrincipal(user, sid));
            return Results.Ok(new { id = user.Id, user.EmployeeNo, name = user.NameEn, user.NameAr, user.Email, user.Role, user.Language });
        }).RequireRateLimiting("login");

        g.MapPost("/auth/logout", async (HttpContext http, AuthService auth) =>
        {
            await auth.LogoutAsync(http.User.FindFirstValue(AuthService.SessionClaim));
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        }).RequireAuthorization();

        g.MapGet("/auth/me", async (CurrentUser cu) =>
        {
            var u = await cu.RequireAsync();
            return Results.Ok(new
            {
                id = u.Id, u.EmployeeNo, name = u.NameEn, u.NameAr, u.Email, u.Role, department = u.Department?.NameEn,
                u.JobTitle, manager = u.Manager?.NameEn, u.HireDate, u.Language, permissions = Permissions(u.Role)
            });
        }).RequireAuthorization();

        g.MapGet("/auth/csrf", (HttpContext http, IAntiforgery af) => Results.Ok(new { token = af.GetAndStoreTokens(http).RequestToken }))
            .RequireAuthorization();

        g.MapPost("/auth/change-password", async (ChangePasswordBody b, HttpContext http, CurrentUser cu, AuthService auth) =>
        {
            var u = await cu.RequireAsync();
            await auth.ChangePasswordAsync(u.Id, http.User.FindFirstValue(AuthService.SessionClaim)!, b.CurrentPassword, b.NewPassword, b.ConfirmPassword);
            return Results.NoContent();
        }).RequireAuthorization();

        g.MapPut("/auth/language", async (LanguageBody b, CurrentUser cu, IDbContextFactory<ErosDb> f) =>
        {
            var u = await cu.RequireAsync();
            await using var db = await f.CreateDbContextAsync();
            await db.Users.Where(x => x.Id == u.Id).ExecuteUpdateAsync(x => x.SetProperty(p => p.Language, b.Language == "ar" ? "ar" : "en"));
            return Results.NoContent();
        }).RequireAuthorization();
    }

    public static string[] Permissions(Role role) => role switch
    {
        Role.Admin => ["requests.own", "approvals.admin", "requests.all", "requests.export", "orders.fulfil", "holidays.manage", "users.manage", "catalog.manage", "jobs.run"],
        Role.HrOfficer => ["requests.own", "approvals.hr", "documents.complete", "requests.all", "requests.export", "holidays.manage"],
        Role.Manager => ["requests.own", "approvals.manager", "approvals.bulk"],
        _ => ["requests.own"]
    };

    // ================================================================ requests

    private static void MapRequests(RouteGroupBuilder g)
    {
        g.MapGet("/requests", async (HttpContext http, RequestQueryService q) =>
        {
            var query = ParseQuery(http.Request.Query);
            var page = await q.ListAsync(query);
            return Results.Ok(new { items = page.Items.Select(RowDto), page.Page, page.PageSize, page.Total });
        });

        g.MapGet("/requests/export.csv", async (HttpContext http, RequestQueryService q) =>
        {
            var bytes = await q.ExportCsvAsync(ParseQuery(http.Request.Query), ApiLanguage(http));
            return Results.File(bytes, "text/csv; charset=utf-8", $"eros-requests-{DateTime.UtcNow:yyyyMMdd-HHmm}.csv");
        });

        g.MapGet("/requests/{id:int}", async (int id, RequestQueryService q, IClock clock) => Results.Ok(DetailsDto(await q.GetAsync(id), clock)));

        g.MapPost("/requests/leave", async (CreateLeaveBody b, RequestService s, RequestQueryService q, IClock clock) =>
            await Created(await s.SaveAsync(new SaveCommand(null, null, RequestType.Leave, b.ToInput(), null, null, [], [], b.Submit)), q, clock));
        g.MapPost("/requests/order", async (CreateOrderBody b, RequestService s, RequestQueryService q, IClock clock) =>
            await Created(await s.SaveAsync(new SaveCommand(null, null, RequestType.Order, null, b.ToInput(), null, [], [], b.Submit)), q, clock));
        g.MapPost("/requests/document", async (CreateDocumentBody b, RequestService s, RequestQueryService q, IClock clock) =>
            await Created(await s.SaveAsync(new SaveCommand(null, null, RequestType.Document, null, null, b.ToInput(), [], [], b.Submit)), q, clock));

        g.MapPut("/requests/{id:int}", async (int id, JsonElement body, RequestService s, RequestQueryService q, IDbContextFactory<ErosDb> f, IClock clock) =>
        {
            RequestType type;
            await using (var db = await f.CreateDbContextAsync())
                type = await db.Requests.Where(r => r.Id == id).Select(r => (RequestType?)r.Type).FirstOrDefaultAsync() ?? throw AppException.NotFound();
            int? version = body.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
            var submit = body.TryGetProperty("submit", out var sb) && sb.ValueKind == JsonValueKind.True;
            var raw = body.GetRawText();
            var cmd = type switch
            {
                RequestType.Leave => new SaveCommand(id, version, type, JsonSerializer.Deserialize<CreateLeaveBody>(raw, Json)!.ToInput(), null, null, [], [], submit),
                RequestType.Order => new SaveCommand(id, version, type, null, JsonSerializer.Deserialize<CreateOrderBody>(raw, Json)!.ToInput(), null, [], [], submit),
                _ => new SaveCommand(id, version, type, null, null, JsonSerializer.Deserialize<CreateDocumentBody>(raw, Json)!.ToInput(), [], [], submit),
            };
            await s.SaveAsync(cmd);
            return Results.Ok(DetailsDto(await q.GetAsync(id), clock));
        });

        g.MapDelete("/requests/{id:int}", async (int id, RequestService s) =>
        {
            await s.DeleteAsync(id);
            return Results.NoContent();
        });

        g.MapPost("/requests/{id:int}/submit", async (int id, VersionBody? b, RequestService s, RequestQueryService q, IClock clock) =>
            await Ok(await s.SubmitAsync(id, b?.Version), q, clock));
        g.MapPost("/requests/{id:int}/approve", async (int id, ActionBody? b, RequestService s, RequestQueryService q, IClock clock) =>
            await Ok(await s.ApproveAsync(id, b?.Version, b?.Comment), q, clock));
        g.MapPost("/requests/{id:int}/reject", async (int id, ActionBody? b, RequestService s, RequestQueryService q, IClock clock) =>
            await Ok(await s.RejectAsync(id, b?.Version, b?.Comment), q, clock));
        g.MapPost("/requests/{id:int}/return", async (int id, ActionBody? b, RequestService s, RequestQueryService q, IClock clock) =>
            await Ok(await s.ReturnAsync(id, b?.Version, b?.Comment), q, clock));
        g.MapPost("/requests/{id:int}/cancel", async (int id, CancelBody? b, RequestService s, RequestQueryService q, IClock clock) =>
            await Ok(await s.CancelAsync(id, b?.Version, b?.Reason), q, clock));
        g.MapPost("/requests/{id:int}/mark-ordered", async (int id, OrderedBody? b, RequestService s, RequestQueryService q, IClock clock) =>
            await Ok(await s.MarkOrderedAsync(id, b?.Version, b?.SupplierRef), q, clock));
        g.MapPost("/requests/{id:int}/mark-delivered", async (int id, DeliveredBody? b, RequestService s, RequestQueryService q, IClock clock) =>
            await Ok(await s.MarkDeliveredAsync(id, b?.Version, b?.DeliveryDate), q, clock));

        g.MapPost("/requests/{id:int}/complete", async (int id, HttpRequest req, RequestService s, RequestQueryService q, IClock clock) =>
        {
            var form = await req.ReadFormAsync();
            int? version = int.TryParse(form["version"], out var v) ? v : null;
            if (form.Files.Count > 1) throw AppException.Field("file", "val.onePdf");
            var file = form.Files.Count == 1 ? await ToUpload(form.Files[0]) : null;
            return await Ok(await s.CompleteAsync(id, version, file), q, clock);
        });

        g.MapPost("/requests/bulk-approve", async (BulkBody b, RequestService s) =>
        {
            var results = await s.BulkApproveAsync((b.Items ?? []).Select(i => (i.Id, i.Version)).ToList());
            return Results.Ok(new
            {
                succeeded = results.Where(r => r.Success).Select(r => new { r.Id, r.RequestNo }),
                failed = results.Where(r => !r.Success).Select(r => new { r.Id, r.RequestNo, code = r.Error!.Code, reason = r.Error.MessageKey })
            });
        });

        g.MapPost("/requests/{id:int}/attachments", async (int id, HttpRequest req, RequestService s, RequestQueryService q, IClock clock) =>
        {
            var form = await req.ReadFormAsync();
            int? version = int.TryParse(form["version"], out var v) ? v : null;
            var uploads = new List<FileUpload>();
            foreach (var f in form.Files) uploads.Add(await ToUpload(f));
            if (uploads.Count == 0) throw AppException.Field("files", "MSG-04");
            await s.ModifyAsync(id, version, uploads, []);
            return Results.Ok(DetailsDto(await q.GetAsync(id), clock));
        });

        g.MapGet("/attachments/{id:int}", async (int id, RequestQueryService q) =>
        {
            var (att, stream) = await q.OpenAttachmentAsync(id);
            return Results.File(stream, att.ContentType, att.FileName);
        });

        g.MapDelete("/attachments/{id:int}", async (int id, RequestService s, IDbContextFactory<ErosDb> f) =>
        {
            int requestId;
            await using (var db = await f.CreateDbContextAsync())
                requestId = await db.Attachments.Where(a => a.Id == id && a.Kind == AttachmentKind.Supporting).Select(a => (int?)a.RequestId).FirstOrDefaultAsync()
                            ?? throw AppException.NotFound();
            await s.ModifyAsync(requestId, null, [], [id]);
            return Results.NoContent();
        });

        g.MapGet("/leave/balance", async (int? year, int? userId, CurrentUser cu, LeaveBalanceService b, IClock clock) =>
        {
            var me = await cu.RequireAsync();
            var target = userId ?? me.Id;
            if (target != me.Id && me.Role is not (Role.HrOfficer or Role.Admin)) throw AppException.Forbidden();
            var list = await b.GetAllAsync(target, year ?? clock.Today.Year);
            return Results.Ok(list.Select(x => new { leaveType = x.Type, x.Year, x.Entitlement, x.CarryOver, x.Approved, x.Pending, x.Available }));
        });

        g.MapGet("/leave/calculate", async (DateOnly start, DateOnly end, bool? halfDay, CurrentUser cu, CalendarService cal) =>
        {
            await cu.RequireAsync();
            if (end < start) throw AppException.Field("end", "val.endBeforeStart");
            return Results.Ok(new
            {
                workingDays = cal.LeaveDays(start, end, halfDay == true),
                excludedHolidays = cal.HolidaysBetween(start, end).Select(h => new { h.Date, name = h.NameEn, h.NameAr })
            });
        });

        g.MapGet("/notifications", async (CurrentUser cu, NotificationService n) =>
        {
            var me = await cu.RequireAsync();
            var (unread, items) = await n.LatestAsync(me.Id);
            return Results.Ok(new { unreadCount = unread, items = items.Select(i => new { i.Id, i.RequestId, i.RequestNo, @event = i.Event, i.Read, i.CreatedAt }) });
        });
        g.MapPost("/notifications/{id:int}/read", async (int id, CurrentUser cu, NotificationService n) =>
        {
            var me = await cu.RequireAsync();
            await n.MarkReadAsync(me.Id, id);
            return Results.NoContent();
        });
        g.MapPost("/notifications/read-all", async (CurrentUser cu, NotificationService n) =>
        {
            var me = await cu.RequireAsync();
            await n.MarkAllReadAsync(me.Id);
            return Results.NoContent();
        });
    }

    // ================================================================ reference data

    private static void MapReference(RouteGroupBuilder g)
    {
        g.MapGet("/catalog-items", async (bool? includeInactive, CurrentUser cu, CatalogService c) =>
        {
            var me = await cu.RequireAsync();
            var all = includeInactive == true && me.Role == Role.Admin;
            return Results.Ok(await c.ListAsync(activeOnly: !all));
        });
        g.MapPost("/catalog-items", async (CatalogInput i, CatalogService c) => Results.Created("", await c.SaveAsync(null, i)));
        g.MapPut("/catalog-items/{id:int}", async (int id, CatalogInput i, CatalogService c) => Results.Ok(await c.SaveAsync(id, i)));

        g.MapGet("/holidays", async (int? year, HolidayService h) => Results.Ok(await h.ListAsync(year)));
        g.MapPost("/holidays", async (HolidayInput i, HolidayService h) => Results.Created("", await h.SaveAsync(null, i)));
        g.MapPut("/holidays/{id:int}", async (int id, HolidayInput i, HolidayService h) => Results.Ok(await h.SaveAsync(id, i)));
        g.MapDelete("/holidays/{id:int}", async (int id, HolidayService h) =>
        {
            await h.DeleteAsync(id);
            return Results.NoContent();
        });

        g.MapGet("/departments", async (UserAdminService u) => Results.Ok((await u.DepartmentsAsync()).Select(d => new { d.Id, name = d.NameEn, d.NameAr })));
    }

    // ================================================================ admin

    private static void MapAdmin(RouteGroupBuilder g)
    {
        g.MapGet("/users", async (string? q, Role? role, int? departmentId, UserStatus? status, int? page, int? pageSize, UserAdminService u) =>
        {
            var r = await u.ListAsync(new UserQuery { Q = q, Role = role, DepartmentId = departmentId, Status = status, Page = page ?? 1, PageSize = pageSize ?? 10 });
            return Results.Ok(new { items = r.Items, r.Page, r.PageSize, r.Total });
        });
        g.MapGet("/users/{id:int}", async (int id, UserAdminService u) => Results.Ok(UserDto(await u.GetAsync(id))));
        g.MapPost("/users", async (UserInput i, UserAdminService u) => Results.Created("", UserDto(await u.CreateAsync(i))));
        g.MapPut("/users/{id:int}", async (int id, UserInput i, UserAdminService u) => Results.Ok(UserDto(await u.UpdateAsync(id, i))));
        g.MapPost("/users/{id:int}/deactivate", async (int id, UserAdminService u) => { await u.DeactivateAsync(id); return Results.NoContent(); });
        g.MapPost("/users/{id:int}/activate", async (int id, UserAdminService u) => { await u.ActivateAsync(id); return Results.NoContent(); });
        g.MapPost("/users/{id:int}/unlock", async (int id, UserAdminService u) => { await u.UnlockAsync(id); return Results.NoContent(); });
        g.MapGet("/users/{id:int}/balances", async (int id, int? year, UserAdminService u, IClock clock) =>
            Results.Ok((await u.BalancesAsync(id, year ?? clock.Today.Year)).Select(b => new { b.LeaveType, b.Year, b.Entitlement, b.CarryOver })));
        g.MapPut("/users/{id:int}/balances", async (int id, BalanceBody b, UserAdminService u) =>
        {
            await u.SetBalanceAsync(id, b.Year, b.LeaveType, b.Entitlement, b.CarryOver);
            return Results.NoContent();
        });
        g.MapPost("/users/import", async (HttpRequest req, UserAdminService u) =>
        {
            string csv;
            if (req.HasFormContentType)
            {
                var form = await req.ReadFormAsync();
                if (form.Files.Count == 0) throw AppException.Field("file", "MSG-04");
                using var reader = new StreamReader(form.Files[0].OpenReadStream());
                csv = await reader.ReadToEndAsync();
            }
            else
            {
                using var reader = new StreamReader(req.Body);
                csv = await reader.ReadToEndAsync();
            }
            var (imported, errors) = await u.ImportAsync(csv);
            return errors.Count == 0
                ? Results.Ok(new { imported })
                : Results.UnprocessableEntity(new { code = "IMPORT_INVALID", imported = 0, errors = errors.Select(e => new { e.Row, e.Field, code = e.Code }) });
        });

        g.MapPost("/admin/jobs/escalation/run", async (CurrentUser cu, EscalationService e) =>
        {
            var me = await cu.RequireAsync();
            if (me.Role != Role.Admin) throw AppException.Forbidden();
            return Results.Ok(new { escalated = await e.RunAsync() });
        });
    }

    // ================================================================ test support (non-production)

    private static void MapDev(RouteGroupBuilder g)
    {
        g.MapPost("/dev/reset", (IDbContextFactory<ErosDb> f, IClock clock, FileStore files, CalendarService cal) =>
        {
            using var db = f.CreateDbContext();
            db.Database.EnsureDeleted();
            files.Clear();
            db.Database.EnsureCreated();
            Seeder.Seed(db, clock, files);
            cal.Invalidate();
            return Results.Ok(new { reset = true });
        });

        g.MapPost("/dev/clock", (ClockBody b, IClock clock) =>
        {
            clock.Set(b.Now?.UtcDateTime);
            return Results.Ok(new { now = Iso(clock.UtcNow, clock), today = clock.Today, overridden = clock.IsOverridden });
        });
        g.MapGet("/dev/clock", (IClock clock) => Results.Ok(new { now = Iso(clock.UtcNow, clock), today = clock.Today, overridden = clock.IsOverridden }));

        g.MapGet("/dev/outbox", async (IDbContextFactory<ErosDb> f, IClock clock) =>
        {
            await using var db = await f.CreateDbContextAsync();
            var mails = await db.EmailOutbox.AsNoTracking().OrderByDescending(m => m.Id).ToListAsync();
            return Results.Ok(mails.Select(m => new { m.Id, m.To, m.Subject, m.Body, m.Language, sentAt = Iso(m.SentAt, clock) }));
        });
        g.MapDelete("/dev/outbox", async (IDbContextFactory<ErosDb> f) =>
        {
            await using var db = await f.CreateDbContextAsync();
            await db.EmailOutbox.ExecuteDeleteAsync();
            return Results.NoContent();
        });
    }

    // ================================================================ helpers

    private static async Task<IResult> Created(Request r, RequestQueryService q, IClock clock) =>
        Results.Created($"/api/v1/requests/{r.Id}", DetailsDto(await q.GetAsync(r.Id), clock));

    private static async Task<IResult> Ok(Request r, RequestQueryService q, IClock clock) =>
        Results.Ok(DetailsDto(await q.GetAsync(r.Id), clock));

    private static async Task<FileUpload> ToUpload(IFormFile f)
    {
        if (f.Length > FileStore.MaxBytes) throw new AppException("FILE_TOO_LARGE", 413, "MSG-12");
        using var ms = new MemoryStream();
        await f.CopyToAsync(ms);
        return new FileUpload(f.FileName, f.ContentType ?? "", ms.ToArray());
    }

    public static RequestQuery ParseQuery(IQueryCollection qs)
    {
        static IEnumerable<string> Many(IQueryCollection qs, string key) =>
            qs[key].SelectMany(v => (v ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        static T? ParseEnum<T>(string s) where T : struct, Enum =>
            Enum.TryParse<T>(s.Replace("_", ""), true, out var v) ? v : null;
        static DateOnly? Date(string? s) => DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

        var q = new RequestQuery
        {
            Scope = qs["scope"].FirstOrDefault() ?? "mine",
            Types = Many(qs, "type").Select(ParseEnum<RequestType>).Where(x => x.HasValue).Select(x => x!.Value).ToList(),
            Statuses = Many(qs, "status").Select(ParseEnum<RequestStatus>).Where(x => x.HasValue).Select(x => x!.Value).ToList(),
            From = Date(qs["from"]),
            To = Date(qs["to"]),
            Q = qs["q"],
            Employee = qs["employee"],
            DepartmentId = int.TryParse(qs["department"], out var dep) ? dep : null,
            Page = int.TryParse(qs["page"], out var p) ? p : 1,
            PageSize = int.TryParse(qs["pageSize"], out var ps) ? ps : 10,
        };
        var sort = (qs["sort"].FirstOrDefault() ?? "submittedAt,desc").Split(',');
        q.Sort = sort[0];
        q.Desc = sort.Length < 2 || sort[1].Equals("desc", StringComparison.OrdinalIgnoreCase);
        return q;
    }

    public static DateTimeOffset? Iso(DateTime? utc, IClock clock)
    {
        if (utc is null) return null;
        var local = clock.ToLocal(utc.Value);
        return new DateTimeOffset(local, clock.Zone.GetUtcOffset(utc.Value));
    }

    private static object RowDto(RequestRow r) => new
    {
        r.Id, r.RequestNo, r.Type, r.Status, currentStep = r.Step, r.Version,
        owner = new { id = r.OwnerId, employeeNo = r.OwnerEmployeeNo, name = r.OwnerNameEn, nameAr = r.OwnerNameAr, department = r.DepartmentEn },
        currentApprover = r.ApproverNameEn,
        r.CreatedAt, r.SubmittedAt, r.FinalDecisionAt,
        leave = r.Type == RequestType.Leave ? new { leaveType = r.LeaveType, r.StartDate, r.EndDate, r.HalfDay, workingDays = r.Days } : null,
        order = r.Type == RequestType.Order ? new { itemCount = r.ItemCount, total = r.Total } : null,
        document = r.Type == RequestType.Document ? new { documentType = r.DocumentType, language = r.DocumentLanguage } : null,
    };

    private static object DetailsDto(RequestDetails d, IClock clock)
    {
        var r = d.Request;
        return new
        {
            r.Id, r.RequestNo, r.Type, r.Status, currentStep = r.CurrentStep, r.Version, r.Escalated, r.ReturnComment,
            owner = new { id = r.OwnerId, r.Owner!.EmployeeNo, name = r.Owner.NameEn, r.Owner.NameAr, department = r.Owner.Department?.NameEn },
            currentApprover = r.CurrentApprover is null ? null : new { r.CurrentApprover.Id, name = r.CurrentApprover.NameEn },
            createdAt = Iso(r.CreatedAt, clock), submittedAt = Iso(r.SubmittedAt, clock), finalDecisionAt = Iso(r.FinalDecisionAt, clock),
            leave = r.Leave is null ? null : new
            {
                r.Leave.LeaveType, r.Leave.StartDate, r.Leave.EndDate, r.Leave.HalfDay, r.Leave.WorkingDays, r.Leave.Reason, r.Leave.ContactPhone, r.Leave.CancelReason
            },
            order = r.Order is null ? null : new
            {
                r.Order.Location, r.Order.HomeAddress, r.Order.NeededBy, r.Order.Justification, r.Order.Subtotal, r.Order.Vat, r.Order.Total,
                r.Order.SupplierRef, r.Order.DeliveryDate,
                lines = r.Lines.OrderBy(l => l.Id).Select(l => new
                {
                    l.CatalogItemId, code = l.CatalogItem?.Code, name = l.CatalogItem?.NameEn, nameAr = l.CatalogItem?.NameAr, l.UnitPrice, l.Quantity, l.LineTotal
                })
            },
            document = r.Document is null ? null : new
            {
                r.Document.DocumentType, r.Document.Language, r.Document.AddressedTo, r.Document.Purpose, r.Document.Copies, r.Document.IncludeSalary
            },
            attachments = r.Attachments.Where(a => a.Kind == AttachmentKind.Supporting || d.CanDownloadIssued).OrderBy(a => a.Id)
                .Select(a => new { a.Id, a.FileName, a.ContentType, a.SizeBytes, a.Kind, uploadedAt = Iso(a.UploadedAt, clock) }),
            timeline = d.Audit.Select(a => new
            {
                a.Action, actor = a.ActorEn ?? "System", from = a.From, to = a.To, a.Comment, at = Iso(a.CreatedAt, clock),
                escalatedFrom = a.MetaFromEn, escalatedTo = a.Action == "ESCALATED" ? a.MetaToEn ?? "HR" : null
            }),
            allowedActions = d.Actions.OrderBy(x => x)
        };
    }

    private static object UserDto(User u) => new
    {
        u.Id, u.EmployeeNo, u.NameEn, u.NameAr, u.Email, u.Role, u.DepartmentId, u.JobTitle, u.ManagerId, u.HireDate, u.Status, u.Language
    };

    // ================================================================ bodies

    public sealed record LoginBody(string? Email, string? Password);
    public sealed record ChangePasswordBody(string? CurrentPassword, string? NewPassword, string? ConfirmPassword);
    public sealed record LanguageBody(string? Language);
    public sealed record VersionBody(int? Version);
    public sealed record ActionBody(int? Version, string? Comment);
    public sealed record CancelBody(int? Version, string? Reason);
    public sealed record OrderedBody(int? Version, string? SupplierRef);
    public sealed record DeliveredBody(int? Version, DateOnly? DeliveryDate);
    public sealed record BulkItem(int Id, int? Version);
    public sealed record BulkBody(List<BulkItem>? Items);
    public sealed record BalanceBody(int Year, LeaveType LeaveType, decimal? Entitlement, decimal? CarryOver);
    public sealed record ClockBody(DateTimeOffset? Now);

    public sealed class CreateLeaveBody
    {
        public LeaveType? LeaveType { get; set; }
        public DateOnly? StartDate { get; set; }
        public DateOnly? EndDate { get; set; }
        public bool HalfDay { get; set; }
        public string? Reason { get; set; }
        public string? ContactPhone { get; set; }
        public bool Submit { get; set; }
        public LeaveInput ToInput() => new() { LeaveType = LeaveType, StartDate = StartDate, EndDate = EndDate, HalfDay = HalfDay, Reason = Reason, ContactPhone = ContactPhone };
    }

    public sealed class CreateOrderBody
    {
        public List<OrderLineInput>? Lines { get; set; }
        public DeliveryLocation? Location { get; set; }
        public string? HomeAddress { get; set; }
        public DateOnly? NeededBy { get; set; }
        public string? Justification { get; set; }
        public bool Submit { get; set; }
        public OrderInput ToInput() => new() { Lines = Lines ?? [], Location = Location, HomeAddress = HomeAddress, NeededBy = NeededBy, Justification = Justification };
    }

    public sealed class CreateDocumentBody
    {
        public DocumentType? DocumentType { get; set; }
        public DocumentLanguage? Language { get; set; }
        public string? AddressedTo { get; set; }
        public string? Purpose { get; set; }
        public int? Copies { get; set; } = 1;
        public bool IncludeSalary { get; set; }
        public bool Submit { get; set; }
        public DocumentInput ToInput() => new() { DocumentType = DocumentType, Language = Language, AddressedTo = AddressedTo, Purpose = Purpose, Copies = Copies, IncludeSalary = IncludeSalary };
    }
}
