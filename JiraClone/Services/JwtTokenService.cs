using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using JiraClone.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace JiraClone.Services;

public sealed class JwtTokenService : IJwtTokenService
{
    public const string SessionIdClaim = "sid";
    private readonly JwtOptions _opt;

    public JwtTokenService(IOptions<JwtOptions> options)
    {
        _opt = options.Value;
        if (string.IsNullOrWhiteSpace(_opt.SigningKey) || Encoding.UTF8.GetByteCount(_opt.SigningKey) < 32)
        {
            throw new InvalidOperationException(
                "Jwt:SigningKey must be set to at least 32 bytes (e.g. a random 64+ character string in appsettings or set JWT__SIGNINGKEY).");
        }
    }

    public static string HashRefreshTokenStatic(string rawToken)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
        return Convert.ToHexString(bytes);
    }

    public string CreateAccessToken(int userId, string email, Guid sessionId)
    {
        var now = DateTime.UtcNow;
        var expires = now.AddMinutes(_opt.AccessTokenMinutes);

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_opt.SigningKey));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString(), ClaimValueTypes.String),
            new(ClaimTypes.Email, email, ClaimValueTypes.String),
            new(JwtRegisteredClaimNames.Sub, userId.ToString(), ClaimValueTypes.String),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"), ClaimValueTypes.String),
            new(SessionIdClaim, sessionId.ToString("D"), ClaimValueTypes.String)
        };

        var token = new JwtSecurityToken(
            _opt.Issuer,
            _opt.Audience,
            claims,
            notBefore: now,
            expires: expires,
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public string CreateRawRefreshToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(48);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public void SetAuthCookies(
        HttpContext httpContext,
        int userId,
        string email,
        Guid sessionId,
        string rawRefreshToken,
        bool rememberMe)
    {
        var access = CreateAccessToken(userId, email, sessionId);
        var handler = new JwtSecurityTokenHandler();
        var jwt = handler.ReadJwtToken(access);
        var accessExpires = jwt.ValidTo;

        var refreshDays = rememberMe ? _opt.RefreshTokenRememberMeDays : _opt.RefreshTokenSessionDays;
        var refreshCookieExpires = DateTime.UtcNow.AddDays(refreshDays);

        var secure = httpContext.Request.IsHttps;
        void Append(string name, string value, DateTimeOffset expires)
        {
            httpContext.Response.Cookies.Append(
                name,
                value,
                new CookieOptions
                {
                    HttpOnly = true,
                    Secure = secure,
                    SameSite = SameSiteMode.Lax,
                    Path = "/",
                    IsEssential = true,
                    Expires = expires
                });
        }

        Append(AuthCookies.Access, access, new DateTimeOffset(accessExpires, TimeSpan.Zero));
        Append(AuthCookies.Refresh, rawRefreshToken, new DateTimeOffset(refreshCookieExpires, TimeSpan.Zero));
        Append(AuthCookies.Session, sessionId.ToString("D"), new DateTimeOffset(refreshCookieExpires, TimeSpan.Zero));
        Append(AuthCookies.Remember, rememberMe ? "1" : "0", new DateTimeOffset(refreshCookieExpires, TimeSpan.Zero));
    }

    public void ClearAuthCookies(HttpContext httpContext)
    {
        var secure = httpContext.Request.IsHttps;
        void Del(string name)
        {
            httpContext.Response.Cookies.Delete(
                name,
                new CookieOptions { Path = "/", Secure = secure });
        }

        Del(AuthCookies.Access);
        Del(AuthCookies.Refresh);
        Del(AuthCookies.Session);
        Del(AuthCookies.Remember);
    }
}
