using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using WorkOps.Options;
using WorkOps.Services;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.Extensions.Options;

namespace WorkOps.Middleware;

public sealed class SlidingSessionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly IWorkOpsRepository _repository;
    private readonly IJwtTokenService _jwt;
    private readonly JwtOptions _opt;

    public SlidingSessionMiddleware(
        RequestDelegate next,
        IWorkOpsRepository repository,
        IJwtTokenService jwt,
        IOptions<JwtOptions> options)
    {
        _next = next;
        _repository = repository;
        _jwt = jwt;
        _opt = options.Value;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (ShouldSkipSessionProcessing(context))
        {
            await _next(context);
            return;
        }

        if (!context.Request.Cookies.TryGetValue(AuthCookies.Session, out var sessionStr) ||
            !Guid.TryParse(sessionStr, out var sessionId))
        {
            await _next(context);
            return;
        }

        var session = await _repository.GetUserSessionAsync(sessionId);
        if (session is null || session.RevokedUtc is not null)
        {
            _jwt.ClearAuthCookies(context);
            await _next(context);
            return;
        }

        var now = DateTime.UtcNow;
        var inactivity = TimeSpan.FromMinutes(_opt.InactivityTimeoutMinutes);
        if (now - session.LastActivityUtc > inactivity)
        {
            await _repository.RevokeUserSessionAsync(sessionId);
            _jwt.ClearAuthCookies(context);
            if (!context.Response.HasStarted)
            {
                await RejectInactivityAsync(context);
            }

            return;
        }

        context.Request.Cookies.TryGetValue(AuthCookies.Access, out var accessToken);
        var accessUsable = !string.IsNullOrEmpty(accessToken) && !IsJwtExpired(accessToken);

        if (accessUsable)
        {
            await _repository.UpdateSessionLastActivityOnlyAsync(sessionId, now);
            await _next(context);
            return;
        }

        if (!context.Request.Cookies.TryGetValue(AuthCookies.Refresh, out var rawRefresh) ||
            string.IsNullOrEmpty(rawRefresh))
        {
            _jwt.ClearAuthCookies(context);
            await _next(context);
            return;
        }

        var providedHash = JwtTokenService.HashRefreshTokenStatic(rawRefresh);
        if (!AreHexHashEqual(providedHash, session.RefreshTokenHash))
        {
            await _repository.RevokeUserSessionAsync(sessionId);
            _jwt.ClearAuthCookies(context);
            await _next(context);
            return;
        }

        var email = await _repository.GetUserEmailByIdAsync(session.UserId);
        if (string.IsNullOrEmpty(email))
        {
            await _repository.RevokeUserSessionAsync(sessionId);
            _jwt.ClearAuthCookies(context);
            await _next(context);
            return;
        }

        var role = await _repository.GetUserRoleByEmailAsync(email);
        if (string.IsNullOrWhiteSpace(role))
        {
            await _repository.RevokeUserSessionAsync(sessionId);
            _jwt.ClearAuthCookies(context);
            await _next(context);
            return;
        }

        var newRaw = _jwt.CreateRawRefreshToken();
        var newHash = JwtTokenService.HashRefreshTokenStatic(newRaw);
        await _repository.UpdateSessionRefreshAndActivityAsync(sessionId, newHash, now);

        var emailNorm = email.Trim().ToLowerInvariant();
        var permissions = await _repository.GetPermissionsForRoleAsync(role);
        var login = await _repository.GetUserLoginContextByEmailAsync(emailNorm);
        _jwt.SetAuthCookies(
            context,
            session.UserId,
            emailNorm,
            role,
            permissions,
            sessionId,
            newRaw,
            AuthCookies.IsRememberMeFromRequest(context.Request),
            login?.OrgId,
            login?.OrgStatus,
            login?.OrgName);

        await _next(context);
    }

    private static bool IsJwtExpired(string token)
    {
        try
        {
            var handler = new JwtSecurityTokenHandler();
            var jwt = handler.ReadJwtToken(token);
            return jwt.ValidTo < DateTime.UtcNow;
        }
        catch
        {
            return true;
        }
    }

    private static bool AreHexHashEqual(string a, string b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        if (a.Length % 2 != 0)
        {
            return false;
        }

        try
        {
            return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(a), Convert.FromHexString(b));
        }
        catch
        {
            return false;
        }
    }

    private static bool ShouldSkipSessionProcessing(HttpContext context)
    {
        var p = context.Request.Path.Value ?? "";

        if (p.StartsWith("/login", StringComparison.OrdinalIgnoreCase) ||
            p.StartsWith("/signup", StringComparison.OrdinalIgnoreCase) ||
            p.StartsWith("/register", StringComparison.OrdinalIgnoreCase) ||
            p.StartsWith("/logout", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(p, "/", StringComparison.Ordinal))
        {
            return true;
        }

        if (p.StartsWith("/Error", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (p.StartsWith("/css/", StringComparison.OrdinalIgnoreCase) ||
            p.StartsWith("/js/", StringComparison.OrdinalIgnoreCase) ||
            p.StartsWith("/lib/", StringComparison.OrdinalIgnoreCase) ||
            p.StartsWith("/_framework", StringComparison.OrdinalIgnoreCase) ||
            p.StartsWith("/_content", StringComparison.OrdinalIgnoreCase) ||
            p.StartsWith("/favicon", StringComparison.OrdinalIgnoreCase) ||
            p.StartsWith("/fonts/", StringComparison.OrdinalIgnoreCase) ||
            p.StartsWith("/WorkOps.", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static async Task RejectInactivityAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            const string json = """{"message":"Session expired due to inactivity."}""";
            context.Response.ContentType = "application/json; charset=utf-8";
            await context.Response.WriteAsync(json, context.RequestAborted);
            return;
        }

        var returnUrl = context.Request.GetEncodedPathAndQuery();
        var login = $"/login?expired=1&returnUrl={Uri.EscapeDataString(returnUrl)}";
        context.Response.Redirect(login);
    }
}
