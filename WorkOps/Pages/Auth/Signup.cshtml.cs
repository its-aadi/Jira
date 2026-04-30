using System.ComponentModel.DataAnnotations;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Auth;

[AllowAnonymous]
public class SignupModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public SignupModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    [BindProperty]
    public SignupInput Input { get; set; } = new();

    public IActionResult OnGet()
    {
        TempData.SetInfo("Self signup is disabled. Contact an administrator to onboard you.");
        return RedirectToPage("/Auth/Login");
    }

    public async Task<IActionResult> OnPostAsync()
    {
        TempData.SetInfo("Self signup is disabled. Contact an administrator to onboard you.");
        return RedirectToPage("/Auth/Login");
    }

    public class SignupInput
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
        [Display(Name = "Password")]
        public string Password { get; set; } = string.Empty;

        [Required]
        [DataType(DataType.Password)]
        [Compare(nameof(Password))]
        [Display(Name = "Confirm password")]
        public string ConfirmPassword { get; set; } = string.Empty;

        [Range(typeof(bool), "true", "true", ErrorMessage = "Please choose \"I agree to the workspace terms and product updates.\" to continue.")]
        public bool AcceptTerms { get; set; }
    }
}
