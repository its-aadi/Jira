using System.ComponentModel.DataAnnotations;
using JiraClone.Models;
using JiraClone.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JiraClone.Pages.Auth;

[AllowAnonymous]
public class SignupModel : PageModel
{
    private readonly IJiraRepository _repository;

    public SignupModel(IJiraRepository repository)
    {
        _repository = repository;
    }

    [BindProperty]
    public SignupInput Input { get; set; } = new();

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        try
        {
            await _repository.CreateUserAsync(new UserCreateInput
            {
                FirstName = Input.FirstName,
                LastName = Input.LastName,
                Email = Input.Email,
                Password = Input.Password
            });
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.Email)}", ex.Message);
            return Page();
        }

        return RedirectToPage("/Auth/Login", new { registered = true });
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

        [Range(typeof(bool), "true", "true", ErrorMessage = "You must accept the terms to continue.")]
        public bool AcceptTerms { get; set; }
    }
}
