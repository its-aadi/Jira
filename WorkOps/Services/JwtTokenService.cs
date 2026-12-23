using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using WorkOps.Models;
using WorkOps.Options;

namespace WorkOps.Services;

public class JwtTokenService : IJwtTokenService
{
    private readonly JwtOptions _opt;

    public JwtTokenService(IOptions<JwtOptions> options)
    {
        _opt = options.Value;
    }

    public string CreateRawRefreshToken() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    public string CreateAccessToken(int userId, string email, string role, IEnumerable<string> permissions, Guid sessionId,
        int? orgId = null, string? orgStatus = null, string? orgName = null)
    {
        var utcNow = DateTime.UtcNow;
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_opt.SigningKey));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString(CultureInfo.InvariantCulture)),
            new(ClaimTypes.Email, email),
            new(ClaimTypes.Role, role),
            new(JwtClaims.SessionId, sessionId.ToString("D"))
        };
        if (orgId is int oid && oid > 0)
        {
            claims.Add(new Claim(JwtClaims.OrgId, oid.ToString(CultureInfo.InvariantCulture)));
        }

        if (!string.IsNullOrWhiteSpace(orgStatus))
        {
            claims.Add(new Claim(JwtClaims.OrgStatus, orgStatus.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(orgName))
        {
            claims.Add(new Claim(JwtClaims.OrgName, orgName.Trim()));
        }

        foreach (var p in permissions.Distinct(StringComparer.Ordinal))
        {
            if (!string.IsNullOrWhiteSpace(p))
                claims.Add(new Claim(PermissionClaimTypes.Permission, p.Trim()));
        }

        var token = new JwtSecurityToken(
            issuer: _opt.Issuer,
            audience: _opt.Audience,
            claims: claims,
            notBefore: utcNow,
            expires: utcNow.AddMinutes(_opt.AccessTokenMinutes),
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public void SetAuthCookies(HttpContext httpContext, int userId, string email, string role,
        IEnumerable<string> permissions, Guid sessionId, string rawRefreshToken, bool rememberMe,
        int? orgId = null, string? orgStatus = null, string? orgName = null)
    {
        var accessToken = CreateAccessToken(userId, email, role, permissions, sessionId, orgId, orgStatus, orgName);
        var secureCookie = httpContext.Request.IsHttps;
        var accessMinutes = Math.Max(1, _opt.AccessTokenMinutes);
        var refreshDays = rememberMe ? _opt.RefreshTokenRememberMeDays : _opt.RefreshTokenSessionDays;
        var refreshExpiry = DateTimeOffset.UtcNow.AddDays(refreshDays);

        httpContext.Response.Cookies.Append(AuthCookies.Access, accessToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = secureCookie,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            Expires = DateTimeOffset.UtcNow.AddMinutes(accessMinutes),
            IsEssential = true
        });

        httpContext.Response.Cookies.Append(AuthCookies.Refresh, rawRefreshToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = secureCookie,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            Expires = refreshExpiry,
            IsEssential = true
        });

        httpContext.Response.Cookies.Append(AuthCookies.Session, sessionId.ToString("D"), new CookieOptions
        {
            HttpOnly = true,
            Secure = secureCookie,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            Expires = refreshExpiry,
            IsEssential = true
        });

        if (rememberMe)
        {
            httpContext.Response.Cookies.Append(AuthCookies.Remember, "1", new CookieOptions
            {
                HttpOnly = true,
                Secure = secureCookie,
                SameSite = SameSiteMode.Lax,
                Path = "/",
                Expires = refreshExpiry,
                IsEssential = true
            });
        }
        else
        {
            httpContext.Response.Cookies.Delete(AuthCookies.Remember, new CookieOptions { Path = "/" });
        }
    }

    public void ClearAuthCookies(HttpContext httpContext)
    {
        static void delete(HttpResponse res, string name)
            => res.Cookies.Delete(name, new CookieOptions { Path = "/" });

        delete(httpContext.Response, AuthCookies.Access);
        delete(httpContext.Response, AuthCookies.Refresh);
        delete(httpContext.Response, AuthCookies.Session);
        delete(httpContext.Response, AuthCookies.Remember);
        delete(httpContext.Response, AuthCookies.OrgContext);
    }

    /// <summary>SHA-256 hex (lowercase) of the UTF-8 refresh token string.</summary>
    public static string HashRefreshTokenStatic(string rawRefreshToken)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(rawRefreshToken));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

/// <summary>Custom JWT claim names issued by <see cref="JwtTokenService"/>.</summary>
public static class JwtClaims
{
    public const string SessionId = "sid";
    public const string OrgId = "orgid";
    public const string OrgStatus = "orgstatus";
    public const string OrgName = "orgname";
}
