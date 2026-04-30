using Microsoft.AspNetCore.Http;

namespace WorkOps.Services;

public interface IJwtTokenService
{
    string CreateRawRefreshToken();

    string CreateAccessToken(int userId, string email, string role, IEnumerable<string> permissions, Guid sessionId);

    void SetAuthCookies(HttpContext httpContext, int userId, string email, string role, IEnumerable<string> permissions,
        Guid sessionId, string rawRefreshToken, bool rememberMe);

    void ClearAuthCookies(HttpContext httpContext);
}
