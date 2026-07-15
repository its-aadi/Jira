using System.Text;
using System.Security.Claims;
using WorkOps.Hubs;
using WorkOps.Middleware;
using WorkOps.Models;
using WorkOps.Options;
using WorkOps.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHttpContextAccessor();
builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.SectionName));
builder.Services.Configure<TimesheetReminderOptions>(builder.Configuration.GetSection(TimesheetReminderOptions.SectionName));
builder.Services.AddSingleton<TimesheetComplianceService>();
builder.Services.AddSingleton<IAuthorizationPolicyProvider, WorkOpsPermissionPolicyProvider>();
builder.Services.AddSingleton<IJwtTokenService, JwtTokenService>();
builder.Services.AddSingleton<IWorkOpsRepository, SqlWorkOpsRepository>();
builder.Services.AddSingleton<Microsoft.AspNetCore.SignalR.IUserIdProvider, NameIdentifierUserIdProvider>();
builder.Services.AddSignalR();

var signingKey = builder.Configuration["Jwt:SigningKey"];
if (string.IsNullOrEmpty(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
{
    throw new InvalidOperationException("Jwt:SigningKey in configuration must be at least 32 bytes (use a long random string or set JWT__SIGNINGKEY).");
}

var keyBytes = Encoding.UTF8.GetBytes(signingKey);

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidateAudience = true,
            ValidAudience = builder.Configuration["Jwt:Audience"],
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(keyBytes),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(2)
        };
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                if (string.IsNullOrEmpty(context.Token) &&
                    context.Request.Cookies.TryGetValue(AuthCookies.Access, out var token))
                {
                    context.Token = token;
                }

                return Task.CompletedTask;
            },
            OnChallenge = context =>
            {
                if (context.Request.Path.StartsWithSegments("/api"))
                {
                    return Task.CompletedTask;
                }

                var path = context.Request.Path.Value ?? "";
                if (path.StartsWith("/login", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("/logout", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.CompletedTask;
                }

                context.HandleResponse();
                if (context.Response.HasStarted)
                {
                    return Task.CompletedTask;
                }

                var returnUrl = context.Request.GetEncodedPathAndQuery();
                var login = $"/login?returnUrl={Uri.EscapeDataString(returnUrl)}";
                context.Response.Redirect(login);
                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

builder.Services.AddRazorPages();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var repository = scope.ServiceProvider.GetRequiredService<IWorkOpsRepository>();
    await repository.InitializeAsync();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseRouting();

app.UseMiddleware<SlidingSessionMiddleware>();

app.UseAuthentication();
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        var user = context.User;
        if (path.StartsWith("/admin", StringComparison.OrdinalIgnoreCase) &&
            !user.CanManageUsers())
        {
            context.Response.Redirect("/Dashboard");
            return;
        }

        if ((path.StartsWith("/projects/create", StringComparison.OrdinalIgnoreCase) ||
             path.StartsWith("/projects/edit", StringComparison.OrdinalIgnoreCase) ||
             path.StartsWith("/projects/workflow", StringComparison.OrdinalIgnoreCase)) &&
            !user.CanManageProjects())
        {
            context.Response.Redirect("/Dashboard");
            return;
        }

        if (path.StartsWith("/issues/create", StringComparison.OrdinalIgnoreCase) &&
            !user.CanEditWorkItems())
        {
            context.Response.Redirect("/Dashboard");
            return;
        }
    }

    await next();
});
app.UseMiddleware<TimesheetReminderMiddleware>();
app.UseMiddleware<NoCachePrivatePagesMiddleware>();
app.UseAuthorization();

app.MapGet("/api/auth/session/ping", () => Results.Ok(new { ok = true }))
    .RequireAuthorization();

app.MapGet("/api/timesheets/reminder", async (HttpContext http, IWorkOpsRepository repository, IOptions<TimesheetReminderOptions> options) =>
    {
        var userIdRaw = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdRaw, out var userId) || userId <= 0)
        {
            return Results.Unauthorized();
        }

        if (http.User.IsAdmin())
        {
            return Results.Json(new
            {
                show = false,
                reminderType = (string?)null,
                workDate = (string?)null,
                message = (string?)null,
                intervalMinutes = options.Value.ReminderIntervalMinutes,
                snoozeMinutes = options.Value.SnoozeMinutes
            });
        }

        var reminder = await repository.GetTimesheetReminderAsync(userId, options.Value.ReminderHourLocal);
        return Results.Json(new
        {
            show = reminder.Show,
            reminderType = reminder.ReminderType,
            workDate = reminder.WorkDate,
            message = reminder.Message,
            intervalMinutes = options.Value.ReminderIntervalMinutes,
            snoozeMinutes = options.Value.SnoozeMinutes
        });
    })
    .RequireAuthorization();

app.MapGet("/api/users/search", async (string? q, IWorkOpsRepository repository) =>
    Results.Json(await repository.SearchUserDisplayNamesAsync(q, 20)))
    .RequireAuthorization();

app.MapGet("/api/projects/{projectId:int}/assignable-user-names", async (int projectId, string? q, IWorkOpsRepository repository) =>
    Results.Json(await repository.SearchProjectAssignableUserDisplayNamesAsync(projectId, q, 20)))
    .RequireAuthorization();

app.MapGet("/api/users/mention-search", async (string? q, IWorkOpsRepository repository) =>
    Results.Json((await repository.SearchUsersForMentionsAsync(q, 20))
        .Select(x => new { id = x.Id, label = x.Label })))
    .RequireAuthorization();

app.MapGet("/api/projects/{projectId:int}/link-options", async (int projectId, string kind, IWorkOpsRepository repository) =>
    {
        var parentType = string.Equals(kind, "epic", StringComparison.OrdinalIgnoreCase)
            ? IssueTypeExtensions.Epic
            : IssueTypeExtensions.Story;
        var list = await repository.GetIssuesForParentLinkAsync(projectId, parentType);
        return Results.Json(list.Select(x => new
        {
            x.Id,
            x.Label,
            startDate = x.StartDate?.ToString("yyyy-MM-dd"),
            endDate = x.EndDate?.ToString("yyyy-MM-dd")
        }).ToList());
    })
    .RequireAuthorization();

app.MapGet("/api/notifications/push/public-key", (IConfiguration configuration) =>
    {
        var publicKey = configuration["WebPush:PublicKey"];
        if (string.IsNullOrWhiteSpace(publicKey))
        {
            return Results.NotFound(new { message = "Web push public key is not configured." });
        }

        return Results.Ok(new { publicKey });
    })
    .RequireAuthorization();

app.MapPost("/api/notifications/push/subscribe", async (
        PushSubscriptionRequest request,
        HttpContext http,
        IWorkOpsRepository repository) =>
    {
        if (!TryGetCurrentUserId(http.User, out var userId))
        {
            return Results.Unauthorized();
        }

        if (string.IsNullOrWhiteSpace(request.Endpoint) ||
            string.IsNullOrWhiteSpace(request.Keys.P256dh) ||
            string.IsNullOrWhiteSpace(request.Keys.Auth))
        {
            return Results.BadRequest(new { message = "Invalid push subscription payload." });
        }

        await repository.UpsertPushSubscriptionAsync(userId, request.Endpoint, request.Keys.P256dh, request.Keys.Auth);
        return Results.Ok(new { ok = true });
    })
    .RequireAuthorization();

app.MapDelete("/api/notifications/push/unsubscribe", async (
        string endpoint,
        HttpContext http,
        IWorkOpsRepository repository) =>
    {
        if (!TryGetCurrentUserId(http.User, out var userId))
        {
            return Results.Unauthorized();
        }

        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return Results.BadRequest(new { message = "Endpoint is required." });
        }

        await repository.RemovePushSubscriptionAsync(userId, endpoint);
        return Results.Ok(new { ok = true });
    })
    .RequireAuthorization();

app.MapGet("/", (HttpContext http) =>
    http.User?.Identity?.IsAuthenticated == true
        ? Results.Redirect("/Dashboard")
        : Results.Redirect("/login"))
    .AllowAnonymous();

app.MapStaticAssets().AllowAnonymous();
app.MapRazorPages()
    .WithStaticAssets();
app.MapHub<NotificationsHub>("/hubs/notifications");

app.Run();

static bool TryGetCurrentUserId(ClaimsPrincipal user, out int userId)
{
    var raw = user.FindFirstValue(ClaimTypes.NameIdentifier);
    if (int.TryParse(raw, out userId) && userId > 0)
    {
        return true;
    }

    userId = 0;
    return false;
}

public sealed record PushSubscriptionRequest(string Endpoint, PushSubscriptionKeys Keys);
public sealed record PushSubscriptionKeys(string P256dh, string Auth);
