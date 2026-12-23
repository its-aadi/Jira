using Microsoft.AspNetCore.Http;

namespace WorkOps.Services;

public interface IJwtTokenService
{
    string CreateRawRefreshToken();

    string CreateAccessToken(int userId, string email, string role, IEnumerable<string> permissions, Guid sessionId,
        int? orgId = null, string? orgStatus = null, string? orgName = null);

    void SetAuthCookies(HttpContext httpContext, int userId, string email, string role, IEnumerable<string> permissions,
        Guid sessionId, string rawRefreshToken, bool rememberMe, int? orgId = null, string? orgStatus = null,
        string? orgName = null);

    void ClearAuthCookies(HttpContext httpContext);
}
