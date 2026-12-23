using System.Security.Claims;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Account;

[Authorize]
public class ProfileModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public ProfileModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    public string? Email { get; private set; }
    public string? UserId { get; private set; }
    public string FirstName { get; private set; } = string.Empty;
    public string LastName { get; private set; } = string.Empty;
    public string FullName { get; private set; } = "Your profile";
    public string Designation { get; private set; } = string.Empty;
    public string Role { get; private set; } = UserRoles.DefaultRoleCode;
    public string RoleLabel { get; private set; } = UserRoles.DefaultRoleCode;
    public string Initials { get; private set; } = "?";
    public bool IsActive { get; private set; } = true;
    public OrganizationDetail? Organization { get; private set; }
    public bool IsBusinessAdmin { get; private set; }
    public bool HasOrgContext { get; private set; }

    public async Task OnGetAsync()
    {
        Email = User.FindFirst(ClaimTypes.Email)?.Value;
        UserId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        Role = User.FindFirst(ClaimTypes.Role)?.Value ?? UserRoles.DefaultRoleCode;
        RoleLabel = FormatRole(Role);
        IsBusinessAdmin = User.IsBusinessAdmin();

        if (int.TryParse(UserId, out var id) && id > 0)
        {
            var profile = await _repository.GetUserProfileByIdAsync(id);
            if (profile is not null)
            {
                FirstName = profile.FirstName.Trim();
                LastName = profile.LastName.Trim();
                Designation = profile.Designation.Trim();
                Email = string.IsNullOrWhiteSpace(profile.Email) ? Email : profile.Email;
                Role = profile.Role;
                RoleLabel = FormatRole(profile.Role);
                IsActive = profile.IsActive;
            }
        }

        FullName = BuildFullName(FirstName, LastName, Email);
        Initials = BuildInitials(FirstName, LastName, Email);

        var orgId = User.GetOrgId();
        if (orgId is null
            && IsBusinessAdmin
            && Request.Cookies.TryGetValue(AuthCookies.OrgContext, out var ctx)
            && int.TryParse(ctx, out var ctxOrgId)
            && ctxOrgId > 0)
        {
            orgId = ctxOrgId;
        }

        if (orgId is int oid)
        {
            Organization = await _repository.GetOrganizationAsync(oid);
            HasOrgContext = Organization is not null;
        }
    }

    private static string FormatRole(string role) => role switch
    {
        UserRoles.BusinessAdmin => "Business Admin",
        UserRoles.Admin => "Organization Admin",
        UserRoles.ProjectAdmin => "Project Admin",
        UserRoles.Contributor => "Contributor",
        UserRoles.ReadOnly => "Viewer",
        _ => role
    };

    private static string BuildFullName(string firstName, string lastName, string? email)
    {
        var name = $"{firstName} {lastName}".Trim();
        if (!string.IsNullOrWhiteSpace(name))
        {
            return name;
        }

        return string.IsNullOrWhiteSpace(email) ? "Your profile" : email;
    }

    private static string BuildInitials(string firstName, string lastName, string? email)
    {
        if (!string.IsNullOrWhiteSpace(firstName) && !string.IsNullOrWhiteSpace(lastName))
        {
            return $"{char.ToUpperInvariant(firstName[0])}{char.ToUpperInvariant(lastName[0])}";
        }

        if (!string.IsNullOrWhiteSpace(firstName))
        {
            return firstName.Length >= 2
                ? firstName[..2].ToUpperInvariant()
                : firstName.ToUpperInvariant();
        }

        var local = email?.Split('@').FirstOrDefault()?.Trim();
        if (string.IsNullOrWhiteSpace(local))
        {
            return "?";
        }

        var parts = local.Split(['.', '-', '_'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
        {
            return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[1][0])}";
        }

        return local.Length >= 2
            ? local[..2].ToUpperInvariant()
            : local.ToUpperInvariant();
    }
}
