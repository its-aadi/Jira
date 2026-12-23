using System.Security.Claims;
using WorkOps.Models;
using Microsoft.AspNetCore.Http;

namespace WorkOps.Services;

public static class RoleAuthorizationExtensions
{
    /// <summary>True when the JWT includes the given permission claim (from <see cref="RolePermissions"/>).</summary>
    public static bool HasPermission(this ClaimsPrincipal? user, string permissionCode)
    {
        return user?.HasClaim(PermissionClaimTypes.Permission, permissionCode) ?? false;
    }

    public static bool CanManageUsers(this ClaimsPrincipal? user)
        => user.IsAdmin() || user.HasPermission(PermissionCodes.UsersManage);

    public static bool CanManageProjects(this ClaimsPrincipal? user)
        => !user.IsAdmin() && user.HasPermission(PermissionCodes.ProjectsManage);

    public static bool CanEditWorkItems(this ClaimsPrincipal? user)
        => !user.IsAdmin() && user.HasPermission(PermissionCodes.WorkItemsEdit);

    public static bool CanViewReports(this ClaimsPrincipal? user)
        => user.IsAdmin() || user.HasPermission(PermissionCodes.ReportsView);

    public static bool IsAdmin(this ClaimsPrincipal? user)
        => string.Equals(
            user?.FindFirstValue(ClaimTypes.Role),
            UserRoles.Admin,
            StringComparison.OrdinalIgnoreCase);

    /// <summary>True only for the platform Business Admin role (not org Admins).</summary>
    public static bool IsBusinessAdmin(this ClaimsPrincipal? user)
        => string.Equals(
            user?.FindFirstValue(ClaimTypes.Role),
            UserRoles.BusinessAdmin,
            StringComparison.OrdinalIgnoreCase);

    /// <summary>Org Admins and platform Business Admins do not log time, so they skip timesheet reminders.</summary>
    public static bool IsExemptFromTimesheetReminder(this ClaimsPrincipal? user)
        => user.IsAdmin() || user.IsBusinessAdmin();

    public static bool CanManageOrganizations(this ClaimsPrincipal? user)
        => user.IsBusinessAdmin() || user.HasPermission(PermissionCodes.OrgsManage);

    public static int? GetOrgId(this ClaimsPrincipal? user)
    {
        var raw = user?.FindFirstValue(JwtClaims.OrgId);
        return int.TryParse(raw, out var id) && id > 0 ? id : null;
    }

    public static string? GetOrgName(this ClaimsPrincipal? user)
        => user?.FindFirstValue(JwtClaims.OrgName);

    public static string? GetOrgStatus(this ClaimsPrincipal? user)
        => user?.FindFirstValue(JwtClaims.OrgStatus);

    /// <summary>
    /// Org id from JWT, or Business Admin org-context cookie. Null for platform-only BA.
    /// </summary>
    public static int? GetScopedOrgId(this ClaimsPrincipal? user, HttpRequest? request = null)
    {
        var orgId = user.GetOrgId();
        if (orgId is not null)
        {
            return orgId;
        }

        if (user.IsBusinessAdmin()
            && request?.Cookies.TryGetValue(AuthCookies.OrgContext, out var ctx) == true
            && int.TryParse(ctx, out var contextOrgId)
            && contextOrgId > 0)
        {
            return contextOrgId;
        }

        return null;
    }

    /// <summary>Business Admin with no org-context cookie — platform shell only.</summary>
    public static bool IsPlatformOnly(this ClaimsPrincipal? user, HttpRequest? request = null)
    {
        if (!user.IsBusinessAdmin())
        {
            return false;
        }

        return user.GetScopedOrgId(request) is null;
    }
}
