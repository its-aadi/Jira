using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages;

[AllowAnonymous]
public class RegisterModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public RegisterModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    [BindProperty]
    public OrgRegistrationInput Input { get; set; } = new();

    [BindProperty(SupportsGet = true)]
    public bool Submitted { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Plan { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? PlanId { get; set; }

    public IReadOnlyList<SubscriptionPlanItem> Plans { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToPage("/Dashboard");
        }

        await LoadPlansAsync();
        ApplyPreferredPlan();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToPage("/Dashboard");
        }

        await LoadPlansAsync();

        if (!ModelState.IsValid)
        {
            return Page();
        }

        try
        {
            await _repository.RegisterOrganizationAsync(Input);
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            TempData.SetError(ex.Message);
            return Page();
        }

        return RedirectToPage("/Register", new { submitted = true });
    }

    private async Task LoadPlansAsync()
    {
        Plans = await _repository.GetSubscriptionPlansAsync(activeOnly: true);
    }

    private void ApplyPreferredPlan()
    {
        if (Input.PlanId > 0 && Plans.Any(p => p.Id == Input.PlanId))
        {
            return;
        }

        if (PlanId is int id && id > 0)
        {
            var byId = Plans.FirstOrDefault(p => p.Id == id);
            if (byId is not null)
            {
                Input.PlanId = byId.Id;
                return;
            }
        }

        if (!string.IsNullOrWhiteSpace(Plan))
        {
            var byCode = Plans.FirstOrDefault(p =>
                string.Equals(p.Code, Plan, StringComparison.OrdinalIgnoreCase));
            if (byCode is not null)
            {
                Input.PlanId = byCode.Id;
                return;
            }
        }

        var featured = Plans.FirstOrDefault(p => p.IsFeatured) ?? Plans.FirstOrDefault();
        if (featured is not null && Input.PlanId <= 0)
        {
            Input.PlanId = featured.Id;
        }
    }
}
