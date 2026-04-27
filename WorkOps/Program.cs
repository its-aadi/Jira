using System.Text;
using WorkOps.Middleware;
using WorkOps.Models;
using WorkOps.Options;
using WorkOps.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHttpContextAccessor();
builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.SectionName));
builder.Services.AddSingleton<IJwtTokenService, JwtTokenService>();
builder.Services.AddSingleton<IWorkOpsRepository, SqlWorkOpsRepository>();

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
                    path.StartsWith("/signup", StringComparison.OrdinalIgnoreCase) ||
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
app.UseMiddleware<NoCachePrivatePagesMiddleware>();
app.UseAuthorization();

app.MapGet("/api/auth/session/ping", () => Results.Ok(new { ok = true }))
    .RequireAuthorization();

app.MapGet("/api/users/search", async (string? q, IWorkOpsRepository repository) =>
    Results.Json(await repository.SearchUserDisplayNamesAsync(q, 20)))
    .RequireAuthorization();

app.MapGet("/api/projects/{projectId:int}/link-options", async (int projectId, string kind, IWorkOpsRepository repository) =>
    {
        var parentType = string.Equals(kind, "epic", StringComparison.OrdinalIgnoreCase)
            ? IssueTypeExtensions.Epic
            : IssueTypeExtensions.Story;
        var list = await repository.GetIssuesForParentLinkAsync(projectId, parentType);
        return Results.Json(list.Select(x => new { x.Id, x.Label }).ToList());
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

app.Run();
