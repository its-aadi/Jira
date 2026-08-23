using System.ComponentModel.DataAnnotations;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Auth;

[AllowAnonymous]
public class ResetPasswordModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public ResetPasswordModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    [BindProperty(SupportsGet = true)]
    public string? Token { get; set; }

    [BindProperty]
    public ResetPasswordInput Input { get; set; } = new();

    public bool TokenValid { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToPage("/Dashboard");
        }

        TokenValid = await ValidateTokenAsync();
        if (!TokenValid)
        {
            TempData.SetError("This reset link is invalid or has expired.");
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToPage("/Dashboard");
        }

        TokenValid = await ValidateTokenAsync();
        if (!TokenValid)
        {
            ModelState.AddModelError(string.Empty, "This reset link is invalid or has expired.");
            return Page();
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var tokenHash = JwtTokenService.HashRefreshTokenStatic(Token!);
        var userId = await _repository.ValidatePasswordResetTokenAsync(tokenHash);
        if (userId is null)
        {
            ModelState.AddModelError(string.Empty, "This reset link is invalid or has expired.");
            TokenValid = false;
            return Page();
        }

        try
        {
            await _repository.ResetUserPasswordAsync(userId.Value, Input.NewPassword);
            await _repository.InvalidatePasswordResetTokensAsync(userId.Value);
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            TempData.SetError(ex.Message);
            return Page();
        }

        TempData.SetSuccess("Your password was updated. You can log in now.");
        return RedirectToPage("/Auth/Login");
    }

    private async Task<bool> ValidateTokenAsync()
    {
        if (string.IsNullOrWhiteSpace(Token))
        {
            return false;
        }

        var tokenHash = JwtTokenService.HashRefreshTokenStatic(Token);
        var userId = await _repository.ValidatePasswordResetTokenAsync(tokenHash);
        return userId is not null;
    }

    public sealed class ResetPasswordInput
    {
        [Required]
        [DataType(DataType.Password)]
        [Display(Name = "New password")]
        [StringLength(100, MinimumLength = 8)]
        public string NewPassword { get; set; } = string.Empty;

        [Required]
        [DataType(DataType.Password)]
        [Display(Name = "Confirm password")]
        [Compare(nameof(NewPassword), ErrorMessage = "Passwords do not match.")]
        public string ConfirmPassword { get; set; } = string.Empty;
    }
}
