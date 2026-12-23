namespace WorkOps.Models;

/// <summary>JWT claim type for permission codes (see <see cref="PermissionCodes"/>).</summary>
public static class PermissionClaimTypes
{
    public const string Permission = "perm";
}

/// <summary>
/// Friendly names for checks in code/middleware/UI. JWT claims use whatever <c>Permissions.[Code]</c> exists in the database.
/// Protecting a Razor page or API with a new code: either add <c>[Authorize(Policy = WorkOpsAuthPolicies.Prefix + "Your.Code")]</c>
/// (constant concatenation works in attributes), or introduce a named const below.
/// </summary>
public static class PermissionCodes
{
    public const string UsersManage = "Users.Manage";
    public const string ProjectsManage = "Projects.Manage";
    public const string WorkItemsEdit = "WorkItems.Edit";
    public const string ReportsView = "Reports.View";
    public const string OrgsManage = "Orgs.Manage";
}

/// <summary>Policy names use prefix <see cref="Prefix"/> + permission code (<see cref="WorkOpsPermissionPolicyProvider"/>).</summary>
public static class WorkOpsAuthPolicies
{
    public const string Prefix = "Perm.";
    public const string UsersManage = Prefix + PermissionCodes.UsersManage;
    public const string ProjectsManage = Prefix + PermissionCodes.ProjectsManage;
    public const string WorkItemsEdit = Prefix + PermissionCodes.WorkItemsEdit;
    public const string ReportsView = Prefix + PermissionCodes.ReportsView;
    public const string OrgsManage = Prefix + PermissionCodes.OrgsManage;

    /// <inheritdoc cref="Prefix"/>
    public static string ForPermission(string permissionCode)
    {
        return Prefix + permissionCode;
    }
}
