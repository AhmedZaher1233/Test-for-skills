using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Eros.Web.Api;
using Eros.Web.Components;
using Eros.Web.Components.Shared;
using Eros.Web.Data;
using Eros.Web.Infrastructure;
using Eros.Web.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var dataDir = Path.Combine(builder.Environment.ContentRootPath, "App_Data");
Directory.CreateDirectory(dataDir);

builder.Services.AddDbContextFactory<ErosDb>(o => o.UseSqlite($"Data Source={Path.Combine(dataDir, "eros.db")}"));

// core
builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddSingleton(new Translations(Path.Combine(AppContext.BaseDirectory, "Localization")));
builder.Services.AddSingleton(new FileStore(Path.Combine(dataDir, "uploads")));
builder.Services.AddSingleton<CalendarService>();
builder.Services.AddSingleton<AuthService>();
builder.Services.AddSingleton<NotificationService>();
builder.Services.AddSingleton<LeaveBalanceService>();
builder.Services.AddScoped<Loc>();
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<RequestService>();
builder.Services.AddScoped<RequestQueryService>();
builder.Services.AddScoped<EscalationService>();
builder.Services.AddScoped<UserAdminService>();
builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<HolidayService>();
builder.Services.AddScoped<ToastService>();
builder.Services.AddScoped<AppEvents>();
builder.Services.AddHostedService<EscalationJob>();
builder.Services.AddHttpContextAccessor();

// UI
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<AuthenticationStateProvider, ErosAuthStateProvider>();

// security
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(WebSetup.ConfigureCookie);
builder.Services.AddAuthorization();
builder.Services.AddAntiforgery(o =>
{
    o.HeaderName = "X-CSRF-Token";
    o.Cookie.Name = "eros_csrf";
    o.Cookie.SameSite = SameSiteMode.Strict;
});
// Spec 9.2: 10 login attempts per minute per IP. Raise Eros:LoginRateLimitPerMinute for heavy automated runs.
var loginLimit = builder.Configuration.GetValue("Eros:LoginRateLimitPerMinute", 10);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("login", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = loginLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    o.OnRejected = async (ctx, _) =>
    {
        if (ctx.HttpContext.Request.Path.StartsWithSegments("/api"))
            await WebSetup.WriteError(ctx.HttpContext, 429, "RATE_LIMITED", "err.rateLimited");
    };
});
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = 20 * 1024 * 1024);
builder.Services.Configure<Microsoft.AspNetCore.Routing.RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper));
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
});

var app = builder.Build();

// database: create and seed on first run
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ErosDb>>().CreateDbContext();
    db.Database.EnsureCreated();
    if (!db.Users.Any())
        Seeder.Seed(db, app.Services.GetRequiredService<IClock>(), app.Services.GetRequiredService<FileStore>());
}

if (!app.Environment.IsDevelopment())
    app.UseExceptionHandler("/error", createScopeForErrors: true);

app.UseSecurityHeaders();
app.UseApiErrors();
app.UseWhen(ctx => !ctx.Request.Path.StartsWithSegments("/api"),
    b => b.UseStatusCodePagesWithReExecute("/404", createScopeForStatusCodePages: true));
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.MapAccountEndpoints();
app.MapErosApi();

app.Run();

public partial class Program;
