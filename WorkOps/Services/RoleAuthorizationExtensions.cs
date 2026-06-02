using System.Security.Claims;
using WorkOps.Models;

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
}
