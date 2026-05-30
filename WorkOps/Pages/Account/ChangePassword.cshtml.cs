using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Account;

[Authorize]
public class ChangePasswordModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public ChangePasswordModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    [BindProperty]
    public ChangePasswordInput Input { get; set; } = new();

    public string? Email { get; private set; }

    public void OnGet()
    {
        Email = User.FindFirst(ClaimTypes.Email)?.Value;
    }

    public async Task<IActionResult> OnPostAsync()
    {
        Email = User.FindFirst(ClaimTypes.Email)?.Value;

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var userIdRaw = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdRaw, out var userId) || userId <= 0)
        {
            return Unauthorized();
        }

        try
        {
            await _repository.ChangeUserPasswordAsync(userId, Input.CurrentPassword, Input.NewPassword);
        }
        catch (InvalidOperationException ex)
        {
            if (ex.Message.Contains("Current password", StringComparison.OrdinalIgnoreCase))
            {
                ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.CurrentPassword)}", ex.Message);
            }
            else
            {
                ModelState.AddModelError(string.Empty, ex.Message);
            }

            TempData.SetError(ex.Message);
            return Page();
        }

        TempData.SetSuccess("Your password was updated.");
        return RedirectToPage("/Account/Profile");
    }
}
