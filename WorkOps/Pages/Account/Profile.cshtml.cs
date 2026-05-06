using System.Security.Claims;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Account;

[Authorize]
public class ProfileModel : PageModel
{
    public sealed record PermissionView(string Code, string Title, string Description);

    public string? Email { get; private set; }
    public string? UserId { get; private set; }
    public string Role { get; private set; } = UserRoles.DefaultRoleCode;
    public string? SessionId { get; private set; }
    public IReadOnlyList<string> Permissions { get; private set; } = [];
    public IReadOnlyList<PermissionView> PermissionViews { get; private set; } = [];

    public void OnGet()
    {
        Email = User.FindFirst(ClaimTypes.Email)?.Value;
        UserId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        Role = User.FindFirst(ClaimTypes.Role)?.Value ?? UserRoles.DefaultRoleCode;
        SessionId = User.FindFirst(JwtClaims.SessionId)?.Value;
        Permissions = User.FindAll(PermissionClaimTypes.Permission)
            .Select(c => c.Value)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(v => v)
            .ToList();

        PermissionViews = Permissions.Select(MapPermission).ToList();
    }

    private static PermissionView MapPermission(string code) => code switch
    {
        PermissionCodes.UsersManage => new PermissionView(
            code,
            "Manage users",
            "Can onboard users, edit user accounts, and manage user access."),
        PermissionCodes.ProjectsManage => new PermissionView(
            code,
            "Manage projects",
            "Can create and configure projects, including workflows and project settings."),
        PermissionCodes.WorkItemsEdit => new PermissionView(
            code,
            "Edit work items",
            "Can create and update issues, comments, and attachments."),
        PermissionCodes.ReportsView => new PermissionView(
            code,
            "View reports",
            "Can access dashboards and reporting insights."),
        _ => new PermissionView(
            code,
            code,
            "Custom permission from the database.")
    };
}
