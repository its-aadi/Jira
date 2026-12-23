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
builder.Services.Configure<EmailOptions>(builder.Configuration.GetSection(EmailOptions.SectionName));
builder.Services.Configure<WebPushOptions>(builder.Configuration.GetSection(WebPushOptions.SectionName));
builder.Services.Configure<GitHubOptions>(builder.Configuration.GetSection(GitHubOptions.SectionName));
builder.Services.Configure<TimelineHealthOptions>(builder.Configuration.GetSection(TimelineHealthOptions.SectionName));
builder.Services.AddSingleton<IEmailSender, EmailSender>();
builder.Services.AddSingleton<INotificationDispatcher, NotificationDispatcher>();
builder.Services.AddHttpClient();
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

var webPushOpts = app.Services.GetRequiredService<IOptions<WebPushOptions>>().Value;
var emailOpts = app.Services.GetRequiredService<IOptions<EmailOptions>>().Value;
var githubOpts = app.Services.GetRequiredService<IOptions<GitHubOptions>>().Value;
IntegrationStartupLogger.LogIntegrationStatus(app.Logger, webPushOpts, emailOpts, githubOpts);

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
app.UseApiKeyAuthentication();
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        var user = context.User;
        if (path.StartsWith("/admin", StringComparison.OrdinalIgnoreCase))
        {
            var isPlatformAdminPath =
                path.StartsWith("/admin/organizations", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/admin/plans", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/admin/features", StringComparison.OrdinalIgnoreCase);

            var allowed = isPlatformAdminPath
                ? user.CanManageOrganizations()
                : user.CanManageUsers();

            if (!allowed)
            {
                context.Response.Redirect("/Dashboard");
                return;
            }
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

        if (http.User.IsExemptFromTimesheetReminder())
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

app.MapGet("/api/notifications/push/public-key", (IOptions<WebPushOptions> options) =>
    {
        if (!options.Value.IsConfigured)
        {
            return Results.NotFound(new { message = "Web push is disabled or not configured.", enabled = options.Value.Enabled });
        }

        return Results.Ok(new { publicKey = options.Value.PublicKey, enabled = true });
    })
    .RequireAuthorization();

app.MapPost("/api/notifications/push/subscribe", async (
        PushSubscriptionRequest request,
        HttpContext http,
        IWorkOpsRepository repository,
        IOptions<WebPushOptions> webPushOptions) =>
    {
        if (!webPushOptions.Value.IsConfigured)
        {
            return Results.Json(new { message = "Web push is disabled or not configured." }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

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

app.MapGet("/api/admin/health/integrations", (IOptions<WebPushOptions> webPush, IOptions<EmailOptions> email, IOptions<GitHubOptions> github) =>
    Results.Ok(new
    {
        webPush = new { enabled = webPush.Value.Enabled, configured = webPush.Value.IsConfigured },
        email = new { enabled = email.Value.Enabled, configured = email.Value.IsConfigured },
        github = new { enabled = github.Value.Enabled, configured = github.Value.IsConfigured }
    }))
    .RequireAuthorization();

app.MapGet("/api/admin/health/webpush", (IOptions<WebPushOptions> options) =>
    Results.Ok(new { enabled = options.Value.Enabled, configured = options.Value.IsConfigured }))
    .RequireAuthorization();

app.MapGet("/api/search/issues", async (HttpContext http, IWorkOpsRepository repository, string? q, int? projectId, string? status, string? type) =>
    {
        if (!TryGetCurrentUserId(http.User, out var userId))
        {
            return Results.Unauthorized();
        }

        var results = await repository.SearchIssuesAsync(userId, q, projectId, status, type);
        return Results.Json(results);
    })
    .RequireAuthorization();

app.MapPost("/api/issues/bulk-update", async (HttpContext http, IWorkOpsRepository repository, BulkUpdateInput input) =>
    {
        if (!TryGetCurrentUserId(http.User, out var userId))
        {
            return Results.Unauthorized();
        }

        if (!http.User.CanEditWorkItems())
        {
            return Results.Forbid();
        }

        try
        {
            await repository.BulkUpdateIssuesAsync(userId, input);
            return Results.Ok(new { ok = true });
        }
        catch (UnauthorizedAccessException ex)
        {
            return Results.Json(new { message = ex.Message }, statusCode: 403);
        }
    })
    .RequireAuthorization();

app.MapGet("/api/v1/projects", async (IWorkOpsRepository repository) =>
    Results.Json(await repository.GetProjectsListAsync()))
    .RequireAuthorization();

app.MapGet("/api/v1/issues/{id:int}", async (int id, IWorkOpsRepository repository) =>
    {
        var issue = await repository.GetIssueAsync(id);
        return issue is null ? Results.NotFound() : Results.Json(issue);
    })
    .RequireAuthorization();

app.MapPost("/api/v1/apikeys", async (HttpContext http, IWorkOpsRepository repository, CreateApiKeyRequest request) =>
    {
        if (!TryGetCurrentUserId(http.User, out var userId))
        {
            return Results.Unauthorized();
        }

        var key = await repository.CreateApiKeyAsync(userId, request.Name);
        return Results.Ok(new { apiKey = key });
    })
    .RequireAuthorization();

app.MapPost("/api/integrations/github/webhook", async (
        HttpContext http,
        IWorkOpsRepository repository,
        IOptions<GitHubOptions> githubOptions,
        ILogger<Program> logger) =>
    {
        if (!githubOptions.Value.Enabled)
        {
            return Results.Json(new { message = "GitHub integration is disabled." }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        using var reader = new StreamReader(http.Request.Body);
        var body = await reader.ReadToEndAsync();
        logger.LogInformation("GitHub webhook received: {Length} bytes", body.Length);

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            var root = doc.RootElement;
            var commits = root.TryGetProperty("commits", out var commitsEl) ? commitsEl : default;
            if (commits.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var commit in commits.EnumerateArray())
                {
                    var message = commit.TryGetProperty("message", out var msgEl) ? msgEl.GetString() ?? "" : "";
                    var url = commit.TryGetProperty("url", out var urlEl) ? urlEl.GetString() ?? "" : "";
                    var match = System.Text.RegularExpressions.Regex.Match(message, @"([A-Z]+-\d+)");
                    if (match.Success)
                    {
                        var issueId = await repository.ResolveIssueIdByKeyAsync(match.Groups[1].Value);
                        if (issueId is int id)
                        {
                            await repository.AddIssueExternalLinkAsync(id, "GitHub", "Commit", url, message);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to parse GitHub webhook");
        }

        return Results.Ok();
    })
    .AllowAnonymous();

app.MapGet("/api/integrations/github/authorize", (IOptions<GitHubOptions> githubOptions, int projectId, HttpContext http) =>
    {
        if (!githubOptions.Value.IsConfigured)
        {
            return Results.Json(new { message = "GitHub OAuth is disabled or not configured." }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var redirectUri = $"{http.Request.Scheme}://{http.Request.Host}{githubOptions.Value.CallbackPath}";
        var state = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{projectId}"));
        var url =
            $"https://github.com/login/oauth/authorize?client_id={Uri.EscapeDataString(githubOptions.Value.ClientId)}&redirect_uri={Uri.EscapeDataString(redirectUri)}&scope=repo&state={Uri.EscapeDataString(state)}";
        return Results.Redirect(url);
    })
    .RequireAuthorization();

app.MapGet("/api/integrations/github/callback", async (
        string code,
        string state,
        IWorkOpsRepository repository,
        IOptions<GitHubOptions> githubOptions,
        IHttpClientFactory httpClientFactory,
        ILogger<Program> logger) =>
    {
        if (!githubOptions.Value.IsConfigured)
        {
            return Results.Json(new { message = "GitHub OAuth is disabled or not configured." }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            return Results.BadRequest(new { message = "Missing OAuth code." });
        }

        int projectId;
        try
        {
            projectId = int.Parse(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(state)));
        }
        catch
        {
            return Results.BadRequest(new { message = "Invalid OAuth state." });
        }

        var client = httpClientFactory.CreateClient();
        using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, "https://github.com/login/oauth/access_token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = githubOptions.Value.ClientId,
                ["client_secret"] = githubOptions.Value.ClientSecret,
                ["code"] = code
            })
        };
        tokenRequest.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));

        try
        {
            var tokenResponse = await client.SendAsync(tokenRequest);
            var tokenJson = await tokenResponse.Content.ReadAsStringAsync();
            using var doc = System.Text.Json.JsonDocument.Parse(tokenJson);
            var accessToken = doc.RootElement.TryGetProperty("access_token", out var tokenEl)
                ? tokenEl.GetString()
                : null;

            if (string.IsNullOrWhiteSpace(accessToken))
            {
                logger.LogWarning("GitHub OAuth token exchange failed: {Body}", tokenJson);
                return Results.BadRequest(new { message = "GitHub authorization failed." });
            }

            var existing = await repository.GetProjectIntegrationAsync(projectId, "GitHub");
            var repo = existing?.RepoFullName ?? string.Empty;
            var secret = existing?.WebhookSecret ?? Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
            await repository.SaveProjectIntegrationAsync(projectId, "GitHub", repo, accessToken, secret);
            return Results.Redirect($"/Projects/Integrations/{projectId}?connected=1");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "GitHub OAuth callback failed");
            return Results.BadRequest(new { message = "GitHub authorization failed." });
        }
    })
    .AllowAnonymous();

app.MapPost("/api/integrations/slack/notify", async (SlackNotifyRequest request) =>
    {
        if (string.IsNullOrWhiteSpace(request.WebhookUrl))
        {
            return Results.BadRequest();
        }

        using var client = new HttpClient();
        var payload = System.Text.Json.JsonSerializer.Serialize(new { text = request.Message });
        await client.PostAsync(request.WebhookUrl, new StringContent(payload, Encoding.UTF8, "application/json"));
        return Results.Ok();
    })
    .RequireAuthorization();

app.MapGet("/", (HttpContext http) =>
    http.User?.Identity?.IsAuthenticated == true
        ? Results.Redirect("/Dashboard")
        : Results.Redirect("/home"))
    .AllowAnonymous();

app.MapStaticAssets().AllowAnonymous();
app.MapRazorPages()
    .WithStaticAssets();
app.MapHub<NotificationsHub>("/hubs/notifications");
app.MapHub<CollaborationHub>("/hubs/collaborations");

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
public sealed record CreateApiKeyRequest(string Name);
public sealed record SlackNotifyRequest(string WebhookUrl, string Message);
