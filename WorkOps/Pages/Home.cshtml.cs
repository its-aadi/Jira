using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages;

[AllowAnonymous]
public class HomeModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public HomeModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    public IReadOnlyList<SubscriptionPlanItem> Plans { get; private set; } = [];
    public IReadOnlyList<AppFeatureItem> CatalogFeatures { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToPage("/Dashboard");
        }

        Plans = await _repository.GetSubscriptionPlansAsync(activeOnly: true);
        CatalogFeatures = (await _repository.GetAppFeaturesAsync())
            .Where(f => f.IsActive)
            .ToList();
        return Page();
    }
}
