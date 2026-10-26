using System.Globalization;
using System.Text.RegularExpressions;
using Eros.Web.Data;
using Eros.Web.Domain;
using Eros.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Eros.Web.Services;

public sealed class UserInput
{
    public string? EmployeeNo { get; set; }
    public string? NameEn { get; set; }
    public string? NameAr { get; set; }
    public string? Email { get; set; }
    public int? DepartmentId { get; set; }
    public string? JobTitle { get; set; }
    public Role? Role { get; set; }
    public int? ManagerId { get; set; }
    public DateOnly? HireDate { get; set; }
    public string? Password { get; set; }
}

public sealed record UserRow(int Id, string EmployeeNo, string NameEn, string? NameAr, string Email, Role Role, string DepartmentEn, string DepartmentAr,
    string JobTitle, string? ManagerNameEn, string? ManagerNameAr, DateOnly HireDate, UserStatus Status, bool Locked);

public sealed record ImportRowError(int Row, string Field, string Code, IReadOnlyDictionary<string, object?>? Args);

public sealed class UserQuery
{
    public string? Q { get; set; }
    public Role? Role { get; set; }
    public int? DepartmentId { get; set; }
    public UserStatus? Status { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 10;
}

/// <summary>US-024 (Admin only).</summary>
public sealed partial class UserAdminService(IDbContextFactory<ErosDb> dbFactory, CurrentUser currentUser, IClock clock)
{
    private async Task<User> RequireAdminAsync()
    {
        var me = await currentUser.RequireAsync();
        return me.Role == Role.Admin ? me : throw AppException.Forbidden();
    }

    public async Task<List<Department>> DepartmentsAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Departments.AsNoTracking().OrderBy(d => d.NameEn).ToListAsync();
    }

    /// <summary>Active users that can be selected as a manager (any signed-in user may read this list for display).</summary>
    public async Task<List<User>> ActiveUsersAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Users.AsNoTracking().Where(u => u.Status == UserStatus.Active).OrderBy(u => u.NameEn).ToListAsync();
    }

    public async Task<PagedResult<UserRow>> ListAsync(UserQuery q)
    {
        await RequireAdminAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var query = db.Users.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(q.Q))
        {
            var t = q.Q.Trim().ToLower();
            query = query.Where(u => u.NameEn.ToLower().Contains(t) || (u.NameAr != null && u.NameAr.Contains(t))
                                     || u.Email.Contains(t) || u.EmployeeNo.ToLower().Contains(t));
        }
        if (q.Role.HasValue) query = query.Where(u => u.Role == q.Role);
        if (q.DepartmentId.HasValue) query = query.Where(u => u.DepartmentId == q.DepartmentId);
        if (q.Status.HasValue) query = query.Where(u => u.Status == q.Status);
        var total = await query.CountAsync();
        var size = RequestQueryService.PageSizes.Contains(q.PageSize) ? q.PageSize : 10;
        var page = Math.Max(1, q.Page);
        var now = clock.UtcNow;
        var items = await query.OrderBy(u => u.EmployeeNo).Skip((page - 1) * size).Take(size)
            .Select(u => new UserRow(u.Id, u.EmployeeNo, u.NameEn, u.NameAr, u.Email, u.Role, u.Department!.NameEn, u.Department.NameAr,
                u.JobTitle, u.Manager != null ? u.Manager.NameEn : null, u.Manager != null ? u.Manager.NameAr : null, u.HireDate, u.Status,
                u.LockedUntil != null && u.LockedUntil > now))
            .ToListAsync();
        return new PagedResult<UserRow>(items, page, size, total);
    }

    public async Task<User> GetAsync(int id)
    {
        await RequireAdminAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id) ?? throw AppException.NotFound();
    }

    public async Task<User> CreateAsync(UserInput i)
    {
        await RequireAdminAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var errors = await ValidateAsync(db, i, null);
        if (errors.Count > 0) throw AppException.Validation(errors);
        var u = new User { CreatedAt = clock.UtcNow, EmployeeNo = i.EmployeeNo!.Trim().ToUpperInvariant() };
        Apply(u, i);
        u.PasswordHash = AuthService.Hash(i.Password!);
        u.PasswordHistory = u.PasswordHash;
        db.Users.Add(u);
        await db.SaveChangesAsync();
        return u;
    }

    public async Task<User> UpdateAsync(int id, UserInput i)
    {
        await RequireAdminAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == id) ?? throw AppException.NotFound();
        var errors = await ValidateAsync(db, i, u);
        if (errors.Count > 0) throw AppException.Validation(errors);
        Apply(u, i);
        await db.SaveChangesAsync();
        return u;
    }

    private static void Apply(User u, UserInput i)
    {
        u.NameEn = i.NameEn!.Trim();
        u.NameAr = RequestService.Clean(i.NameAr);
        u.Email = i.Email!.Trim().ToLowerInvariant();
        u.DepartmentId = i.DepartmentId!.Value;
        u.JobTitle = i.JobTitle?.Trim() ?? "";
        u.Role = i.Role!.Value;
        u.ManagerId = i.ManagerId;
        u.HireDate = i.HireDate!.Value;
    }

    private async Task<List<FieldError>> ValidateAsync(ErosDb db, UserInput i, User? existing)
    {
        var e = new List<FieldError>();
        if (existing is null)
        {
            var no = i.EmployeeNo?.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(no)) e.Add(new("employeeNo", "MSG-04"));
            else if (!EmployeeNoRegex().IsMatch(no)) e.Add(new("employeeNo", "val.employeeNoFormat"));
            else if (await db.Users.AnyAsync(u => u.EmployeeNo == no)) e.Add(new("employeeNo", "val.employeeNoExists"));

            if (string.IsNullOrEmpty(i.Password)) e.Add(new("password", "MSG-04"));
            else e.AddRange(AuthService.PasswordPolicyErrors(i.Password, "password"));
        }

        var nameEn = i.NameEn?.Trim();
        if (string.IsNullOrEmpty(nameEn)) e.Add(new("nameEn", "MSG-04"));
        else if (nameEn.Length is < 2 or > 100) e.Add(new("nameEn", "val.lengthRange", AppException.A(("min", 2), ("max", 100))));
        var nameAr = RequestService.Clean(i.NameAr);
        if (nameAr is { Length: < 2 or > 100 }) e.Add(new("nameAr", "val.lengthRange", AppException.A(("min", 2), ("max", 100))));

        var email = i.Email?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(email)) e.Add(new("email", "MSG-04"));
        else if (!EmailRegex().IsMatch(email) || email.Length > 254) e.Add(new("email", "val.email"));
        else if (await db.Users.AnyAsync(u => u.Email == email && (existing == null || u.Id != existing.Id))) e.Add(new("email", "MSG-27"));

        if (i.DepartmentId is null) e.Add(new("departmentId", "MSG-04"));
        else if (!await db.Departments.AnyAsync(d => d.Id == i.DepartmentId)) e.Add(new("departmentId", "val.invalidOption"));
        if (i.JobTitle?.Trim().Length > 100) e.Add(new("jobTitle", "val.maxLength", AppException.A(("max", 100))));
        if (i.Role is null) e.Add(new("role", "MSG-04"));

        if (i.HireDate is null) e.Add(new("hireDate", "MSG-04"));
        else if (i.HireDate > clock.Today) e.Add(new("hireDate", "val.hireDateFuture"));

        if (i.ManagerId is { } mid)
        {
            var manager = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == mid);
            if (manager is null || manager.Status != UserStatus.Active || manager.Id == existing?.Id) e.Add(new("managerId", "val.managerInvalid"));
            else if (existing != null && await CreatesCycleAsync(db, existing.Id, mid)) e.Add(new("managerId", "val.managerCycle"));
        }
        return e;
    }

    private static async Task<bool> CreatesCycleAsync(ErosDb db, int userId, int managerId)
    {
        var seen = new HashSet<int>();
        int? current = managerId;
        while (current is { } c && seen.Add(c))
        {
            if (c == userId) return true;
            current = await db.Users.Where(u => u.Id == c).Select(u => u.ManagerId).FirstOrDefaultAsync();
        }
        return false;
    }

    public async Task DeactivateAsync(int id)
    {
        var me = await RequireAdminAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == id) ?? throw AppException.NotFound();
        if (u.Id == me.Id) throw AppException.Rule("val.cannotDeactivateSelf");
        if (await db.Requests.AnyAsync(r => r.CurrentApproverId == id && r.Status == RequestStatus.PendingManager))
            throw AppException.Rule("MSG-28");
        u.Status = UserStatus.Inactive;
        await db.Sessions.Where(s => s.UserId == id).ExecuteUpdateAsync(x => x.SetProperty(s => s.Revoked, true));
        await db.SaveChangesAsync();
    }

    public async Task ActivateAsync(int id)
    {
        await RequireAdminAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == id) ?? throw AppException.NotFound();
        u.Status = UserStatus.Active;
        await db.SaveChangesAsync();
    }

    public async Task UnlockAsync(int id)
    {
        await RequireAdminAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == id) ?? throw AppException.NotFound();
        u.LockedUntil = null;
        u.FailedAttempts = 0;
        await db.SaveChangesAsync();
    }

    public async Task<List<LeaveBalance>> BalancesAsync(int userId, int year)
    {
        await RequireAdminAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var list = await db.LeaveBalances.AsNoTracking().Where(b => b.UserId == userId && b.Year == year).ToListAsync();
        foreach (var t in new[] { LeaveType.Annual, LeaveType.Sick })
            if (list.All(b => b.LeaveType != t))
                list.Add(new LeaveBalance { UserId = userId, Year = year, LeaveType = t, Entitlement = LeaveBalanceService.DefaultEntitlement(t) });
        return list.Where(b => b.LeaveType != LeaveType.Unpaid).OrderBy(b => b.LeaveType).ToList();
    }

    /// <summary>AC-024-07.</summary>
    public async Task SetBalanceAsync(int userId, int year, LeaveType type, decimal? entitlement, decimal? carryOver)
    {
        await RequireAdminAsync();
        var e = new List<FieldError>();
        if (entitlement is null or < 0 or > 60 || entitlement % 0.5m != 0) e.Add(new($"{type}.entitlement", "val.range", AppException.A(("min", 0), ("max", 60))));
        if (type == LeaveType.Annual && (carryOver is null or < 0 or > LeaveBalanceService.MaxCarryOver || carryOver % 0.5m != 0))
            e.Add(new($"{type}.carryOver", "val.range", AppException.A(("min", 0), ("max", 5))));
        if (e.Count > 0) throw AppException.Validation(e);

        await using var db = await dbFactory.CreateDbContextAsync();
        if (!await db.Users.AnyAsync(u => u.Id == userId)) throw AppException.NotFound();
        var b = await db.LeaveBalances.FirstOrDefaultAsync(x => x.UserId == userId && x.Year == year && x.LeaveType == type);
        if (b is null) db.LeaveBalances.Add(b = new LeaveBalance { UserId = userId, Year = year, LeaveType = type });
        b.Entitlement = entitlement!.Value;
        b.CarryOver = type == LeaveType.Annual ? carryOver!.Value : 0;
        await db.SaveChangesAsync();
    }

    public const string ImportHeader = "EmployeeNo,NameEn,NameAr,Email,Department,JobTitle,Role,ManagerEmployeeNo,HireDate,Password";

    /// <summary>AC-024-06: all rows are validated first; nothing is imported when any row is invalid.</summary>
    public async Task<(int Imported, List<ImportRowError> Errors)> ImportAsync(string csv)
    {
        await RequireAdminAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var lines = csv.Replace("\r", "").Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        var errors = new List<ImportRowError>();
        if (lines.Count == 0 || !lines[0].Trim().TrimStart('﻿').Equals(ImportHeader, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add(new ImportRowError(1, "header", "val.importHeader", AppException.A(("header", ImportHeader))));
            return (0, errors);
        }
        if (lines.Count == 1)
        {
            errors.Add(new ImportRowError(1, "file", "val.importEmpty", null));
            return (0, errors);
        }

        var departments = await db.Departments.AsNoTracking().ToListAsync();
        var staged = new List<(int Row, User User, string? ManagerNo)>();
        var fileEmails = new HashSet<string>();
        var fileNos = new HashSet<string>();
        for (var i = 1; i < lines.Count; i++)
        {
            var row = i + 1;
            var c = ParseCsvLine(lines[i]);
            if (c.Count != 10) { errors.Add(new ImportRowError(row, "row", "val.importColumns", null)); continue; }
            var dept = departments.FirstOrDefault(d => d.NameEn.Equals(c[4].Trim(), StringComparison.OrdinalIgnoreCase));
            Role? role = Enum.TryParse<Role>(c[6].Trim().Replace(" ", ""), true, out var rr) ? rr : null;
            DateOnly? hire = DateOnly.TryParseExact(c[8].Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var hd) ? hd : null;
            var input = new UserInput
            {
                EmployeeNo = c[0], NameEn = c[1], NameAr = c[2], Email = c[3], DepartmentId = dept?.Id, JobTitle = c[5],
                Role = role, HireDate = hire, Password = c[9]
            };
            var rowErrors = await ValidateAsync(db, input, null);
            if (dept is null && !string.IsNullOrWhiteSpace(c[4])) rowErrors.Add(new("departmentId", "val.invalidOption"));
            if (role is null && !string.IsNullOrWhiteSpace(c[6])) rowErrors.Add(new("role", "val.invalidOption"));
            if (hire is null && !string.IsNullOrWhiteSpace(c[8])) rowErrors.Add(new("hireDate", "val.dateFormat"));
            var email = c[3].Trim().ToLowerInvariant();
            var no = c[0].Trim().ToUpperInvariant();
            if (email.Length > 0 && !fileEmails.Add(email)) rowErrors.Add(new("email", "MSG-27"));
            if (no.Length > 0 && !fileNos.Add(no)) rowErrors.Add(new("employeeNo", "val.employeeNoExists"));
            foreach (var er in rowErrors.DistinctBy(x => (x.Field, x.Code)))
                errors.Add(new ImportRowError(row, er.Field, er.Code, er.Args));
            if (rowErrors.Count == 0)
            {
                var u = new User { EmployeeNo = no, CreatedAt = clock.UtcNow };
                Apply(u, input);
                u.ManagerId = null;
                u.PasswordHash = AuthService.Hash(input.Password!);
                u.PasswordHistory = u.PasswordHash;
                staged.Add((row, u, RequestService.Clean(c[7])?.ToUpperInvariant()));
            }
        }

        foreach (var (row, _, managerNo) in staged.Where(s => s.ManagerNo != null))
        {
            var exists = staged.Any(s => s.User.EmployeeNo == managerNo)
                         || await db.Users.AnyAsync(u => u.EmployeeNo == managerNo && u.Status == UserStatus.Active);
            if (!exists) errors.Add(new ImportRowError(row, "managerId", "val.managerInvalid", null));
        }
        if (errors.Count > 0) return (0, errors);

        await using var tx = await db.Database.BeginTransactionAsync();
        foreach (var s in staged) db.Users.Add(s.User);
        await db.SaveChangesAsync();
        foreach (var s in staged.Where(s => s.ManagerNo != null))
            s.User.ManagerId = await db.Users.Where(u => u.EmployeeNo == s.ManagerNo).Select(u => u.Id).FirstAsync();
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return (staged.Count, []);
    }

    internal static List<string> ParseCsvLine(string line)
    {
        var result = new List<string>();
        var sb = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (ch == '"') quoted = false;
                else sb.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == ',') { result.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(ch);
        }
        result.Add(sb.ToString());
        return result;
    }

    [GeneratedRegex(@"^EMP-\d{4}$")]
    private static partial Regex EmployeeNoRegex();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailRegex();
}

public sealed class CatalogInput
{
    public string? Code { get; set; }
    public string? NameEn { get; set; }
    public string? NameAr { get; set; }
    public CatalogCategory? Category { get; set; }
    public decimal? UnitPrice { get; set; }
    public int? MaxPerOrder { get; set; }
    public bool Active { get; set; } = true;
}

/// <summary>US-025.</summary>
public sealed partial class CatalogService(IDbContextFactory<ErosDb> dbFactory, CurrentUser currentUser)
{
    public async Task<List<CatalogItem>> ListAsync(bool activeOnly)
    {
        await currentUser.RequireAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var q = db.CatalogItems.AsNoTracking();
        if (activeOnly) q = q.Where(c => c.Active);
        return await q.OrderBy(c => c.Code).ToListAsync();
    }

    public async Task<CatalogItem> SaveAsync(int? id, CatalogInput i)
    {
        var me = await currentUser.RequireAsync();
        if (me.Role != Role.Admin) throw AppException.Forbidden();
        await using var db = await dbFactory.CreateDbContextAsync();
        var item = id is null ? new CatalogItem() : await db.CatalogItems.FirstOrDefaultAsync(c => c.Id == id) ?? throw AppException.NotFound();

        var e = new List<FieldError>();
        var code = i.Code?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(code)) e.Add(new("code", "MSG-04"));
        else if (!CodeRegex().IsMatch(code)) e.Add(new("code", "val.catalogCode"));
        else if (await db.CatalogItems.AnyAsync(c => c.Code == code && c.Id != item.Id)) e.Add(new("code", "val.codeExists"));
        if (string.IsNullOrWhiteSpace(i.NameEn)) e.Add(new("nameEn", "MSG-04"));
        else if (i.NameEn.Trim().Length > 100) e.Add(new("nameEn", "val.maxLength", AppException.A(("max", 100))));
        if (i.NameAr?.Trim().Length > 100) e.Add(new("nameAr", "val.maxLength", AppException.A(("max", 100))));
        if (i.Category is null) e.Add(new("category", "MSG-04"));
        if (i.UnitPrice is null) e.Add(new("unitPrice", "MSG-04"));
        else if (i.UnitPrice is < 0.01m or > 100_000m || decimal.Round(i.UnitPrice.Value, 2) != i.UnitPrice)
            e.Add(new("unitPrice", "val.price"));
        if (i.MaxPerOrder is null) e.Add(new("maxPerOrder", "MSG-04"));
        else if (i.MaxPerOrder is < 1 or > 10) e.Add(new("maxPerOrder", "val.range", AppException.A(("min", 1), ("max", 10))));
        if (e.Count > 0) throw AppException.Validation(e);

        item.Code = code!;
        item.NameEn = i.NameEn!.Trim();
        item.NameAr = i.NameAr?.Trim() ?? "";
        item.Category = i.Category!.Value;
        item.UnitPrice = i.UnitPrice!.Value;
        item.MaxPerOrder = i.MaxPerOrder!.Value;
        item.Active = i.Active;
        if (id is null) db.CatalogItems.Add(item);
        await db.SaveChangesAsync();
        return item;
    }

    [GeneratedRegex(@"^[A-Z]{2}-\d{3}$")]
    private static partial Regex CodeRegex();
}

public sealed class HolidayInput
{
    public DateOnly? Date { get; set; }
    public string? NameEn { get; set; }
    public string? NameAr { get; set; }
}

/// <summary>US-026.</summary>
public sealed class HolidayService(IDbContextFactory<ErosDb> dbFactory, CurrentUser currentUser, IClock clock, CalendarService calendar)
{
    public async Task<List<Holiday>> ListAsync(int? year)
    {
        await currentUser.RequireAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var q = db.Holidays.AsNoTracking();
        if (year.HasValue)
        {
            var start = new DateOnly(year.Value, 1, 1);
            var end = new DateOnly(year.Value, 12, 31);
            q = q.Where(h => h.Date >= start && h.Date <= end);
        }
        return await q.OrderBy(h => h.Date).ToListAsync();
    }

    private async Task RequireManagerOfHolidaysAsync()
    {
        var me = await currentUser.RequireAsync();
        if (me.Role is not (Role.HrOfficer or Role.Admin)) throw AppException.Forbidden();
    }

    public async Task<Holiday> SaveAsync(int? id, HolidayInput i)
    {
        await RequireManagerOfHolidaysAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var h = id is null ? new Holiday() : await db.Holidays.FirstOrDefaultAsync(x => x.Id == id) ?? throw AppException.NotFound();
        if (id is not null && h.Date < clock.Today) throw AppException.Rule("val.holidayPast");

        var e = new List<FieldError>();
        if (i.Date is null) e.Add(new("date", "MSG-04"));
        else if (await db.Holidays.AnyAsync(x => x.Date == i.Date && x.Id != h.Id)) e.Add(new("date", "val.holidayExists"));
        if (string.IsNullOrWhiteSpace(i.NameEn)) e.Add(new("nameEn", "MSG-04"));
        else if (i.NameEn.Trim().Length > 100) e.Add(new("nameEn", "val.maxLength", AppException.A(("max", 100))));
        if (i.NameAr?.Trim().Length > 100) e.Add(new("nameAr", "val.maxLength", AppException.A(("max", 100))));
        if (e.Count > 0) throw AppException.Validation(e);

        h.Date = i.Date!.Value;
        h.NameEn = i.NameEn!.Trim();
        h.NameAr = i.NameAr?.Trim() ?? "";
        if (id is null) db.Holidays.Add(h);
        await db.SaveChangesAsync();
        calendar.Invalidate();
        return h;
    }

    public async Task DeleteAsync(int id)
    {
        await RequireManagerOfHolidaysAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var h = await db.Holidays.FirstOrDefaultAsync(x => x.Id == id) ?? throw AppException.NotFound();
        if (h.Date < clock.Today) throw AppException.Rule("val.holidayPast");
        db.Holidays.Remove(h);
        await db.SaveChangesAsync();
        calendar.Invalidate();
    }
}
