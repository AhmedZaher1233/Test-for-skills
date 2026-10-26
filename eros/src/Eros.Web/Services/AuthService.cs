using System.Security.Claims;
using System.Text.RegularExpressions;
using Eros.Web.Data;
using Eros.Web.Domain;
using Eros.Web.Infrastructure;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Eros.Web.Services;

public enum SessionState { Valid, Revoked, Idle }

public sealed partial class AuthService(IDbContextFactory<ErosDb> dbFactory, IClock clock)
{
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(30);
    public const string SessionClaim = "sid";

    public static string Hash(string password) => BCrypt.Net.BCrypt.HashPassword(password, workFactor: 10);

    /// <summary>US-001. Returns the user and a new session id or throws an <see cref="AppException"/>.</summary>
    public async Task<(User User, string SessionId)> LoginAsync(string? email, string? password)
    {
        var errors = new List<FieldError>();
        if (string.IsNullOrWhiteSpace(email)) errors.Add(new("email", "MSG-04"));
        if (string.IsNullOrEmpty(password)) errors.Add(new("password", "MSG-04"));
        if (errors.Count > 0) throw AppException.Validation(errors);

        var normalized = email!.Trim().ToLowerInvariant();
        await using var db = await dbFactory.CreateDbContextAsync();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == normalized);
        if (user is null) throw InvalidCredentials();

        var now = clock.UtcNow;
        if (user.LockedUntil > now) throw Locked(user.LockedUntil.Value - now);

        if (!BCrypt.Net.BCrypt.Verify(password, user.PasswordHash))
        {
            var lockedNow = RegisterFailure(user, now);
            await db.SaveChangesAsync();
            if (lockedNow) throw Locked(LockDuration);
            throw InvalidCredentials();
        }

        if (user.Status != UserStatus.Active) throw new AppException("ACCOUNT_INACTIVE", 401, "MSG-03");

        user.FailedAttempts = 0;
        user.LockedUntil = null;
        var session = new UserSession { Id = Guid.NewGuid().ToString("N"), UserId = user.Id, CreatedAt = now, LastActivityAt = now };
        db.Sessions.Add(session);
        await db.SaveChangesAsync();
        return (user, session.Id);
    }

    private static bool RegisterFailure(User user, DateTime now)
    {
        user.FailedAttempts++;
        if (user.FailedAttempts < MaxFailedAttempts) return false;
        user.FailedAttempts = 0;
        user.LockedUntil = now + LockDuration;
        return true;
    }

    private static AppException InvalidCredentials() => new("INVALID_CREDENTIALS", 401, "MSG-01");

    private static AppException Locked(TimeSpan remaining) =>
        new("ACCOUNT_LOCKED", 401, "MSG-02", AppException.A(("minutes", (int)Math.Ceiling(Math.Max(1, remaining.TotalMinutes)))));

    public static ClaimsPrincipal CreatePrincipal(User user, string sessionId) =>
        new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.NameEn),
            new Claim(ClaimTypes.Email, user.Email),
            new Claim(ClaimTypes.Role, user.Role.ToString()),
            new Claim(SessionClaim, sessionId),
        ], "eros"));

    /// <summary>Checks the session; an idle session is revoked. When <paramref name="touch"/> is true, activity is recorded.</summary>
    public async Task<SessionState> CheckSessionAsync(string? sessionId, bool touch)
    {
        if (string.IsNullOrEmpty(sessionId)) return SessionState.Revoked;
        await using var db = await dbFactory.CreateDbContextAsync();
        var s = await db.Sessions.FindAsync(sessionId);
        if (s is null || s.Revoked) return SessionState.Revoked;
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == s.UserId);
        if (user is null || user.Status != UserStatus.Active || user.LockedUntil > clock.UtcNow)
        {
            s.Revoked = true;
            await db.SaveChangesAsync();
            return SessionState.Revoked;
        }

        var now = clock.UtcNow;
        if (now - s.LastActivityAt > IdleTimeout)
        {
            // Only a real user action ends the session, so that the user is told why (MSG-26).
            if (touch)
            {
                s.Revoked = true;
                await db.SaveChangesAsync();
            }
            return SessionState.Idle;
        }

        if (touch && now - s.LastActivityAt > TimeSpan.FromSeconds(10))
        {
            s.LastActivityAt = now;
            await db.SaveChangesAsync();
        }
        return SessionState.Valid;
    }

    public async Task<bool> IsRevokedAsync(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId)) return true;
        await using var db = await dbFactory.CreateDbContextAsync();
        var s = await db.Sessions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == sessionId);
        return s is null || s.Revoked;
    }

    public async Task LogoutAsync(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId)) return;
        await using var db = await dbFactory.CreateDbContextAsync();
        var s = await db.Sessions.FindAsync(sessionId);
        if (s is null) return;
        s.Revoked = true;
        await db.SaveChangesAsync();
    }

    /// <summary>AC-005-03: the language choice follows the user to any device.</summary>
    public async Task SetLanguageAsync(int userId, string lang)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(x => x.SetProperty(u => u.Language, lang == "ar" ? "ar" : "en"));
    }

    /// <summary>US-003.</summary>
    public async Task ChangePasswordAsync(int userId, string currentSessionId, string? current, string? newPassword, string? confirm)
    {
        var errors = new List<FieldError>();
        if (string.IsNullOrEmpty(current)) errors.Add(new("currentPassword", "MSG-04"));
        if (string.IsNullOrEmpty(newPassword)) errors.Add(new("newPassword", "MSG-04"));
        if (string.IsNullOrEmpty(confirm)) errors.Add(new("confirmPassword", "MSG-04"));
        if (errors.Count > 0) throw AppException.Validation(errors);

        await using var db = await dbFactory.CreateDbContextAsync();
        var user = await db.Users.FirstAsync(u => u.Id == userId);

        if (!BCrypt.Net.BCrypt.Verify(current, user.PasswordHash))
        {
            // AC-003-04: counts toward lockout. When the account locks, every session of the user ends.
            var lockedNow = RegisterFailure(user, clock.UtcNow);
            if (lockedNow)
                await db.Sessions.Where(s => s.UserId == userId).ExecuteUpdateAsync(x => x.SetProperty(s => s.Revoked, true));
            await db.SaveChangesAsync();
            if (lockedNow) throw new SessionExpiredException(false);
            throw AppException.Field("currentPassword", "val.currentPasswordWrong");
        }

        var policy = PasswordPolicyErrors(newPassword!, "newPassword");
        if (policy.Count > 0) throw AppException.Validation(policy);
        if (newPassword != confirm) throw AppException.Field("confirmPassword", "val.passwordMismatch");

        var history = user.PasswordHistory.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (!history.Contains(user.PasswordHash)) history.Insert(0, user.PasswordHash);
        if (history.Take(3).Any(h => BCrypt.Net.BCrypt.Verify(newPassword, h)))
            throw AppException.Field("newPassword", "MSG-25");

        user.PasswordHash = Hash(newPassword!);
        history.Insert(0, user.PasswordHash);
        user.PasswordHistory = string.Join('\n', history.Take(3));
        user.FailedAttempts = 0;
        await db.Sessions.Where(s => s.UserId == userId && s.Id != currentSessionId)
            .ExecuteUpdateAsync(x => x.SetProperty(s => s.Revoked, true));
        await db.SaveChangesAsync();
    }

    public static IReadOnlyList<(string Key, bool Met)> PasswordRules(string? p)
    {
        p ??= "";
        return
        [
            ("pwd.length", p.Length is >= 8 and <= 64),
            ("pwd.upper", p.Any(char.IsUpper)),
            ("pwd.lower", p.Any(char.IsLower)),
            ("pwd.digit", p.Any(char.IsDigit)),
            ("pwd.special", SpecialRegex().IsMatch(p)),
        ];
    }

    public static List<FieldError> PasswordPolicyErrors(string password, string field) =>
        PasswordRules(password).All(r => r.Met) ? [] : [new FieldError(field, "MSG-24")];

    [GeneratedRegex(@"[^A-Za-z0-9\s]")]
    private static partial Regex SpecialRegex();
}

/// <summary>Resolves the signed-in user for both Blazor circuits and API requests and enforces session validity.</summary>
public sealed class CurrentUser(IDbContextFactory<ErosDb> dbFactory, AuthService auth, IServiceProvider services)
{
    private ClaimsPrincipal? _principal;

    public void SetPrincipal(ClaimsPrincipal principal) => _principal = principal;

    public async Task<ClaimsPrincipal> GetPrincipalAsync()
    {
        if (_principal != null) return _principal;
        var provider = services.GetService<AuthenticationStateProvider>();
        if (provider != null)
        {
            try { return (await provider.GetAuthenticationStateAsync()).User; }
            catch (InvalidOperationException) { }
        }
        return services.GetService<IHttpContextAccessor>()?.HttpContext?.User ?? new ClaimsPrincipal();
    }

    public async Task<int?> GetUserIdAsync()
    {
        var p = await GetPrincipalAsync();
        return int.TryParse(p.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
    }

    public async Task<string?> GetSessionIdAsync() => (await GetPrincipalAsync()).FindFirstValue(AuthService.SessionClaim);

    /// <summary>Returns the active user or throws <see cref="SessionExpiredException"/>. Background polling passes touch = false.</summary>
    public async Task<User> RequireAsync(bool touch = true)
    {
        var p = await GetPrincipalAsync();
        if (!int.TryParse(p.FindFirstValue(ClaimTypes.NameIdentifier), out var id)) throw new SessionExpiredException(false);
        var state = await auth.CheckSessionAsync(p.FindFirstValue(AuthService.SessionClaim), touch);
        if (state != SessionState.Valid) throw new SessionExpiredException(state == SessionState.Idle);
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Users.AsNoTracking().Include(u => u.Department).Include(u => u.Manager).FirstAsync(u => u.Id == id);
    }

    /// <summary>The user without session enforcement (used for rendering chrome only).</summary>
    public async Task<User?> PeekAsync()
    {
        var id = await GetUserIdAsync();
        if (id is null) return null;
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Users.AsNoTracking().Include(u => u.Department).FirstOrDefaultAsync(u => u.Id == id);
    }
}
