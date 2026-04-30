using System.Security.Claims;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Admin;

[Authorize(Policy = WorkOpsAuthPolicies.UsersManage)]
public class UserEditModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public UserEditModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    [BindProperty(SupportsGet = true, Name = "id")]
    public int Id { get; set; }

    [BindProperty]
    public UserAdminEditInput Input { get; set; } = new();

    public IReadOnlyList<LookupItem> Projects { get; private set; } = [];
    public IReadOnlyList<RoleListItem> Roles { get; private set; } = [];

    private async Task LoadLookupsAsync()
    {
        Projects = await _repository.GetProjectLookupAsync();
        Roles = await _repository.GetSystemRolesAsync();
    }

    public async Task<IActionResult> OnGetAsync()
    {
        ViewData["LeftNav"] = "adminUsers";
        await LoadLookupsAsync();

        var user = await _repository.GetUserForAdminEditAsync(Id);
        if (user is null)
        {
            return NotFound();
        }

        Input = new UserAdminEditInput
        {
            FirstName = user.FirstName,
            LastName = user.LastName,
            Email = user.Email,
            Role = user.Role,
            IsActive = user.IsActive,
            NewPassword = null,
            ProjectIds = user.ProjectIds.ToList()
        };

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        ViewData["LeftNav"] = "adminUsers";
        await LoadLookupsAsync();

        var roleKnown =
            Roles.Any(r => string.Equals(r.Code, Input.Role, StringComparison.OrdinalIgnoreCase));
        if (!roleKnown)
        {
            ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.Role)}", "Select a role from the list.");
        }

        var pwd = Input.NewPassword?.Trim();
        if (!string.IsNullOrEmpty(pwd) && pwd.Length < 8)
        {
            ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.NewPassword)}", "Password must be at least 8 characters.");
        }

        var currentIdRaw = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (int.TryParse(currentIdRaw, out var currentId) && currentId == Id && !Input.IsActive)
        {
            ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.IsActive)}", "You cannot deactivate your own account.");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        try
        {
            await _repository.UpdateUserAdminAsync(Id, Input);
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            TempData.SetError(ex.Message);
            return Page();
        }

        TempData.SetSuccess("User updated.");
        return RedirectToPage("/Admin/Users");
    }
}
