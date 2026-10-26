using Eros.Web.Domain;
using Eros.Web.Infrastructure;
using Eros.Web.Services;

namespace Eros.Tests;

/// <summary>BR-L03 working-day arithmetic. Reference week: Sun 15 Nov 2026 is a public holiday.</summary>
public class WorkCalendarTests
{
    private static readonly WorkCalendar Cal = new(new HashSet<DateOnly> { new(2026, 11, 15), new(2026, 12, 31) });

    [Theory]
    [InlineData("2026-11-16", "2026-11-18", 3)] // Mon–Wed
    [InlineData("2026-11-12", "2026-11-16", 2)] // Thu, (Fri, Sat), Sun holiday, Mon
    [InlineData("2026-11-13", "2026-11-14", 0)] // Fri–Sat weekend
    [InlineData("2026-11-15", "2026-11-15", 0)] // holiday only
    [InlineData("2026-12-27", "2026-12-31", 4)] // year-end holiday excluded
    public void Counts_working_days_inclusive(string start, string end, int expected) =>
        Assert.Equal(expected, Cal.CountWorkingDays(DateOnly.Parse(start), DateOnly.Parse(end)));

    [Fact]
    public void Friday_and_Saturday_are_weekend()
    {
        Assert.True(WorkCalendar.IsWeekend(new DateOnly(2026, 10, 30)));
        Assert.True(WorkCalendar.IsWeekend(new DateOnly(2026, 10, 31)));
        Assert.False(WorkCalendar.IsWeekend(new DateOnly(2026, 11, 1)));
    }

    [Fact]
    public void Adds_working_days_skipping_weekend_and_holidays()
    {
        // Thu 12 Nov + 3 working days: Mon 16 (Sun 15 is a holiday), Tue 17, Wed 18
        Assert.Equal(new DateOnly(2026, 11, 18), Cal.AddWorkingDays(new DateOnly(2026, 11, 12), 3));
    }

    [Fact]
    public void Escalation_threshold_counts_days_after_submission()
    {
        // PO-2026-00003 submitted Tue 20 Oct; on Mon 26 Oct it has waited 4 working days (> 3)
        Assert.Equal(4, Cal.WorkingDaysAfter(new DateOnly(2026, 10, 20), new DateOnly(2026, 10, 26)));
        Assert.Equal(0, Cal.WorkingDaysAfter(new DateOnly(2026, 10, 26), new DateOnly(2026, 10, 26)));
    }
}

/// <summary>BR-O04 — BR-O07.</summary>
public class OrderMathTests
{
    [Theory]
    [InlineData("395.75", "55.41", "451.16")]     // half-up, not banker's rounding
    [InlineData("9200.00", "1288.00", "10488.00")]
    [InlineData("2599.98", "364.00", "2963.98")]
    [InlineData("1300.00", "182.00", "1482.00")]
    public void Vat_is_14_percent_rounded_half_up(string subtotal, string vat, string total)
    {
        var s = decimal.Parse(subtotal, Loc.Inv);
        Assert.Equal(decimal.Parse(vat, Loc.Inv), OrderMath.Vat(s));
        Assert.Equal(decimal.Parse(total, Loc.Inv), s + OrderMath.Vat(s));
    }

    [Theory]
    [InlineData("10000.00", false)]
    [InlineData("10000.01", true)]
    [InlineData("10488.00", true)]
    public void Admin_step_only_above_10000(string total, bool expected) =>
        Assert.Equal(expected, OrderMath.NeedsAdmin(decimal.Parse(total, Loc.Inv)));

    [Fact]
    public void Totals_sum_lines()
    {
        var t = OrderMath.Totals([(320.50m, 1), (75.25m, 1)]);
        Assert.Equal((395.75m, 55.41m, 451.16m), t);
    }
}

/// <summary>Section 4 transitions and BR-R03 routing.</summary>
public class WorkflowRuleTests
{
    private static Request Leave(LeaveType type, decimal days, RequestStatus status = RequestStatus.PendingManager, ApprovalStep step = ApprovalStep.Manager) => new()
    {
        Type = RequestType.Leave, Status = status, CurrentStep = step, OwnerId = 1, CurrentApproverId = 2,
        Leave = new LeaveDetail { LeaveType = type, WorkingDays = days, StartDate = new DateOnly(2026, 12, 6) }
    };

    [Theory]
    [InlineData(LeaveType.Annual, 10, ApprovalStep.None)]
    [InlineData(LeaveType.Annual, 11, ApprovalStep.Hr)]
    [InlineData(LeaveType.Sick, 1, ApprovalStep.Hr)]
    [InlineData(LeaveType.Unpaid, 1, ApprovalStep.Hr)]
    public void Leave_routing_after_manager(LeaveType type, int days, ApprovalStep expected) =>
        Assert.Equal(expected, RequestService.NextStepAfterApproval(Leave(type, days)));

    [Fact]
    public void Order_above_threshold_goes_to_admin()
    {
        var r = new Request { Type = RequestType.Order, CurrentStep = ApprovalStep.Manager, Order = new OrderDetail { Total = 10_488m } };
        Assert.Equal(ApprovalStep.Admin, RequestService.NextStepAfterApproval(r));
        r.CurrentStep = ApprovalStep.Admin;
        Assert.Equal(ApprovalStep.None, RequestService.NextStepAfterApproval(r));
    }

    [Fact]
    public void Owner_can_never_act_on_own_request()
    {
        var r = Leave(LeaveType.Annual, 3);
        var owner = new User { Id = 1, Role = Role.Manager };
        var manager = new User { Id = 2, Role = Role.Manager };
        Assert.False(RequestService.CanAct(r, owner));
        Assert.True(RequestService.CanAct(r, manager));
    }

    [Fact]
    public void Hr_pool_can_act_on_hr_step_but_not_on_own()
    {
        var r = Leave(LeaveType.Sick, 2, RequestStatus.PendingHr, ApprovalStep.Hr);
        Assert.True(RequestService.CanAct(r, new User { Id = 5, Role = Role.HrOfficer }));
        Assert.False(RequestService.CanAct(r, new User { Id = 1, Role = Role.HrOfficer }));
        Assert.False(RequestService.CanAct(r, new User { Id = 6, Role = Role.Admin }));
    }

    [Fact]
    public void Approved_leave_cancellable_only_before_start()
    {
        var r = Leave(LeaveType.Annual, 3, RequestStatus.Approved, ApprovalStep.None);
        Assert.True(RequestService.CanCancel(r, new DateOnly(2026, 12, 5)));
        Assert.False(RequestService.CanCancel(r, new DateOnly(2026, 12, 6)));
    }

    [Fact]
    public void Drafts_are_visible_to_owner_only()
    {
        var r = Leave(LeaveType.Annual, 3, RequestStatus.Draft, ApprovalStep.None);
        Assert.True(RequestService.CanView(r, new User { Id = 1 }, false));
        Assert.False(RequestService.CanView(r, new User { Id = 9, Role = Role.Admin }, false));
    }

    [Fact]
    public void Allowed_actions_for_returned_request_owner()
    {
        var r = Leave(LeaveType.Annual, 3, RequestStatus.Returned, ApprovalStep.None);
        var actions = RequestQueryService.AllowedActions(r, new User { Id = 1 }, new DateOnly(2026, 10, 26));
        Assert.Equal(new[] { Actions.Cancel, Actions.Edit, Actions.Submit }.Order(), actions.Order());
    }
}

public class SecurityAndFormatTests
{
    [Theory]
    [InlineData("=SUM(A1)", "\"'=SUM(A1)\"")]
    [InlineData("+1", "\"'+1\"")]
    [InlineData("-1", "\"'-1\"")]
    [InlineData("@cmd", "\"'@cmd\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    public void Csv_cells_neutralise_formulas(string input, string expected) =>
        Assert.Equal(expected, RequestQueryService.Csv(input));

    [Theory]
    [InlineData("Passw0rd!", true)]
    [InlineData("password1!", false)]
    [InlineData("PASSWORD1!", false)]
    [InlineData("Password!", false)]
    [InlineData("Password1", false)]
    [InlineData("Pa1!", false)]
    public void Password_policy(string password, bool valid) =>
        Assert.Equal(valid, AuthService.PasswordPolicyErrors(password, "p").Count == 0);

    [Fact]
    public void File_signature_must_match_extension()
    {
        var pdf = "%PDF-1.4 test"u8.ToArray();
        FileStore.Validate(new FileUpload("a.pdf", "application/pdf", pdf));
        var ex = Assert.Throws<AppException>(() => FileStore.Validate(new FileUpload("a.png", "image/png", pdf)));
        Assert.Equal(415, ex.Status);
    }

    [Fact]
    public void File_over_5MB_rejected()
    {
        var big = new byte[FileStore.MaxBytes + 1];
        "%PDF"u8.CopyTo(big);
        Assert.Equal(413, Assert.Throws<AppException>(() => FileStore.Validate(new FileUpload("a.pdf", "application/pdf", big))).Status);
    }

    [Fact]
    public void English_and_Arabic_translations_have_the_same_keys()
    {
        var t = new Translations(Path.Combine(AppContext.BaseDirectory, "Localization"));
        Assert.Empty(t.Keys("en").Except(t.Keys("ar")));
        Assert.Empty(t.Keys("ar").Except(t.Keys("en")));
    }

    [Fact]
    public void Money_format_per_language()
    {
        var loc = new Loc(new Translations(Path.Combine(AppContext.BaseDirectory, "Localization")), new SystemClock());
        Assert.Equal("EGP 10,488.00", loc.Money(10_488m));
        loc.Init("ar");
        Assert.Equal("10,488.00 ج.م", loc.Money(10_488m));
    }
}
