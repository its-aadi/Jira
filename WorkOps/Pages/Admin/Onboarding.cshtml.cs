using System.ComponentModel.DataAnnotations;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Admin;

[Authorize(Policy = WorkOpsAuthPolicies.UsersManage)]
public class OnboardingModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public OnboardingModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public IReadOnlyList<LookupItem> Projects { get; private set; } = [];
    public IReadOnlyList<RoleListItem> Roles { get; private set; } = [];

    private async Task LoadPageDataAsync()
    {
        ViewData["LeftNav"] = "adminUsers";
        Projects = await _repository.GetProjectLookupAsync();
        Roles = await _repository.GetSystemRolesAsync();
    }

    public async Task OnGetAsync()
    {
        await LoadPageDataAsync();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        await LoadPageDataAsync();

        var roleKnown =
            Roles.Any(r => string.Equals(r.Code, Input.Role, StringComparison.OrdinalIgnoreCase));
        if (!roleKnown)
        {
            ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.Role)}", "Select a role from the list.");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        try
        {
            await _repository.CreateUserWithProjectRightsAsync(new UserOnboardingInput
            {
                FirstName = Input.FirstName,
                LastName = Input.LastName,
                Email = Input.Email,
                Password = Input.Password,
                Role = Input.Role,
                ProjectIds = Input.ProjectIds
            });
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.Email)}", ex.Message);
            TempData.SetError(ex.Message);
            return Page();
        }

        TempData.SetSuccess("User created successfully.");
        return RedirectToPage("/Admin/Users");
    }

    public sealed class InputModel
    {
        [Required]
        [Display(Name = "First name")]
        public string FirstName { get; set; } = string.Empty;

        [Required]
        [Display(Name = "Last name")]
        public string LastName { get; set; } = string.Empty;

        [Required]
        [EmailAddress]
        [Display(Name = "Work email")]
        public string Email { get; set; } = string.Empty;

        [Required]
        [StringLength(100, MinimumLength = 8)]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;

        [Required]
        [StringLength(20)]
        public string Role { get; set; } = UserRoles.DefaultRoleCode;

        public List<int> ProjectIds { get; set; } = [];
    }
}
