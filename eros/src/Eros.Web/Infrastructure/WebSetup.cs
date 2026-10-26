using System.Security.Claims;
using System.Text.Json;
using Eros.Web.Api;
using Eros.Web.Data;
using Eros.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.EntityFrameworkCore;

namespace Eros.Web.Infrastructure;

/// <summary>Re-checks the session of a Blazor circuit every minute so that sign-out in another tab ends it (AC-002-03).</summary>
public sealed class ErosAuthStateProvider(ILoggerFactory loggerFactory, IServiceScopeFactory scopes)
    : RevalidatingServerAuthenticationStateProvider(loggerFactory)
{
    protected override TimeSpan RevalidationInterval => TimeSpan.FromMinutes(1);

    protected override async Task<bool> ValidateAuthenticationStateAsync(AuthenticationState state, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthService>();
        return !await auth.IsRevokedAsync(state.User.FindFirstValue(AuthService.SessionClaim));
    }
}

public static class WebSetup
{
    public const string LanguageCookie = "eros_lang";

    public static void ConfigureCookie(CookieAuthenticationOptions o)
    {
        o.Cookie.Name = "eros_session";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Strict;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.LoginPath = "/login";
        o.AccessDeniedPath = "/403";
        o.ExpireTimeSpan = TimeSpan.FromHours(12);
        o.SlidingExpiration = true;
        o.Events.OnValidatePrincipal = async ctx =>
        {
            var auth = ctx.HttpContext.RequestServices.GetRequiredService<AuthService>();
            var touch = !ctx.HttpContext.Request.Path.StartsWithSegments("/_blazor") && !ctx.HttpContext.Request.Path.StartsWithSegments("/_framework");
            var state = await auth.CheckSessionAsync(ctx.Principal?.FindFirstValue(AuthService.SessionClaim), touch);
            if (state == SessionState.Valid) return;
            if (state == SessionState.Idle) ctx.HttpContext.Items["eros.expired"] = true;
            ctx.RejectPrincipal();
            await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        };
        o.Events.OnRedirectToLogin = ctx =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api"))
                return WriteError(ctx.HttpContext, 401, ctx.HttpContext.Items.ContainsKey("eros.expired") ? "SESSION_EXPIRED" : "UNAUTHENTICATED",
                    ctx.HttpContext.Items.ContainsKey("eros.expired") ? "MSG-26" : "err.unauthenticated");
            var returnUrl = ctx.Request.PathBase + ctx.Request.Path + ctx.Request.QueryString;
            var url = "/login?returnUrl=" + Uri.EscapeDataString(returnUrl);
            if (ctx.HttpContext.Items.ContainsKey("eros.expired")) url += "&reason=expired";
            ctx.Response.Redirect(url);
            return Task.CompletedTask;
        };
        o.Events.OnRedirectToAccessDenied = ctx =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api")) return WriteError(ctx.HttpContext, 403, "FORBIDDEN", "MSG-21");
            ctx.Response.Redirect("/403");
            return Task.CompletedTask;
        };
    }

    /// <summary>Uniform JSON error body: { code, message, details[], traceId } (spec 9.1).</summary>
    public static async Task WriteError(HttpContext http, int status, string code, string messageKey,
        IReadOnlyDictionary<string, object?>? args = null, IReadOnlyList<FieldError>? details = null)
    {
        var loc = http.RequestServices.GetRequiredService<Loc>();
        loc.Init(ApiEndpoints.ApiLanguage(http));
        http.Response.StatusCode = status;
        http.Response.ContentType = "application/json; charset=utf-8";
        await JsonSerializer.SerializeAsync(http.Response.Body, new
        {
            code,
            message = loc.T(messageKey, args),
            details = (details ?? []).Select(d => new { field = d.Field, code = d.Code, message = loc.Message(d) }),
            traceId = http.TraceIdentifier
        }, ApiEndpoints.Json);
    }

    /// <summary>Maps exceptions thrown under /api to the JSON error contract and logs the trace id (NFR-12).</summary>
    public static IApplicationBuilder UseApiErrors(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        if (!http.Request.Path.StartsWithSegments("/api"))
        {
            await next();
            return;
        }
        try
        {
            await next();
        }
        catch (AppException ex) when (!http.Response.HasStarted)
        {
            await WriteError(http, ex.Status, ex.Code, ex.MessageKey, ex.Args, ex.Details);
        }
        catch (SessionExpiredException ex) when (!http.Response.HasStarted)
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            await WriteError(http, 401, "SESSION_EXPIRED", ex.Idle ? "MSG-26" : "err.unauthenticated");
        }
        catch (BadHttpRequestException ex) when (!http.Response.HasStarted)
        {
            http.RequestServices.GetRequiredService<ILogger<AppException>>().LogWarning(ex, "Bad request {TraceId}", http.TraceIdentifier);
            await WriteError(http, ex.StatusCode == 413 ? 413 : 400, ex.StatusCode == 413 ? "FILE_TOO_LARGE" : "BAD_REQUEST",
                ex.StatusCode == 413 ? "MSG-12" : "err.badRequest");
        }
        catch (Exception ex) when (!http.Response.HasStarted)
        {
            http.RequestServices.GetRequiredService<ILogger<AppException>>().LogError(ex, "Unhandled API error {TraceId}", http.TraceIdentifier);
            await WriteError(http, 500, "SERVER_ERROR", "err.server");
        }
    });

    /// <summary>NFR-05 security headers.</summary>
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        var h = http.Response.Headers;
        h["X-Content-Type-Options"] = "nosniff";
        h["X-Frame-Options"] = "DENY";
        h["Referrer-Policy"] = "strict-origin-when-cross-origin";
        h["Content-Security-Policy"] =
            "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; " +
            "font-src 'self' https://fonts.gstatic.com; img-src 'self' data:; connect-src 'self' ws: wss:; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
        await next();
    });

    /// <summary>Non-API account endpoints used by the Blazor UI (forms and full-page redirects).</summary>
    public static void MapAccountEndpoints(this WebApplication app)
    {
        app.MapPost("/account/logout", async (HttpContext http, AuthService auth) =>
        {
            await auth.LogoutAsync(http.User.FindFirstValue(AuthService.SessionClaim));
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Redirect("/login?reason=signedout");
        });

        app.MapGet("/account/expired", async (HttpContext http, AuthService auth, bool? idle) =>
        {
            await auth.LogoutAsync(http.User.FindFirstValue(AuthService.SessionClaim));
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Redirect(idle == false ? "/login" : "/login?reason=expired");
        });

        app.MapGet("/account/lang", async (string? l, string? returnUrl, HttpContext http, IDbContextFactory<ErosDb> f) =>
        {
            var lang = l == "ar" ? "ar" : "en";
            http.Response.Cookies.Append(LanguageCookie, lang, new CookieOptions { MaxAge = TimeSpan.FromDays(365), SameSite = SameSiteMode.Lax, IsEssential = true });
            if (int.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
            {
                await using var db = await f.CreateDbContextAsync();
                await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(x => x.SetProperty(u => u.Language, lang));
            }
            return Results.LocalRedirect(string.IsNullOrEmpty(returnUrl) || !returnUrl.StartsWith('/') || returnUrl.StartsWith("//") ? "/" : returnUrl);
        });
    }
}
