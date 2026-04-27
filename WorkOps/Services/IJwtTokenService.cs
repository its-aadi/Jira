using Microsoft.AspNetCore.Http;

namespace WorkOps.Services;

public interface IJwtTokenService
{
    string CreateAccessToken(int userId, string email, Guid sessionId);

    string CreateRawRefreshToken();

    void SetAuthCookies(
        HttpContext httpContext,
        int userId,
        string email,
        Guid sessionId,
        string rawRefreshToken,
        bool rememberMe);

    void ClearAuthCookies(HttpContext httpContext);
}
