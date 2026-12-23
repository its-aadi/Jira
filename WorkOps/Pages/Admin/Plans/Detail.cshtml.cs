using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Admin.Plans;

[Authorize(Policy = WorkOpsAuthPolicies.OrgsManage)]
public class DetailModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public DetailModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    [BindProperty]
    public SubscriptionPlanInput Input { get; set; } = new();

    public IReadOnlyList<AppFeatureItem> CatalogFeatures { get; private set; } = [];
    public bool IsNew => RouteData.Values["id"] is null
        || !int.TryParse(RouteData.Values["id"]?.ToString(), out var id)
        || id <= 0;

    public int PlanId { get; private set; }

    public async Task<IActionResult> OnGetAsync(int? id)
    {
        ViewData["LeftNav"] = "adminPlans";
        CatalogFeatures = await _repository.GetAppFeaturesAsync();

        if (id is null or <= 0)
        {
            PlanId = 0;
            Input = new SubscriptionPlanInput
            {
                IsActive = true,
                SortOrder = 40,
                FeatureCodes = []
            };
            return Page();
        }

        var plan = await _repository.GetSubscriptionPlanAsync(id.Value);
        if (plan is null)
        {
            return NotFound();
        }

        PlanId = plan.Id;
        Input = new SubscriptionPlanInput
        {
            Code = plan.Code,
            Name = plan.Name,
            Description = plan.Description,
            IsActive = plan.IsActive,
            SortOrder = plan.SortOrder,
            Tagline = plan.Tagline,
            PriceAmount = plan.PriceAmount,
            PricePeriod = plan.PricePeriod,
            SeatNote = plan.SeatNote,
            IsFeatured = plan.IsFeatured,
            BadgeText = plan.BadgeText,
            FeatureCodes = plan.FeatureCodes.ToList()
        };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int? id)
    {
        ViewData["LeftNav"] = "adminPlans";
        CatalogFeatures = await _repository.GetAppFeaturesAsync();
        PlanId = id ?? 0;
        Input.FeatureCodes ??= [];

        if (!ModelState.IsValid)
        {
            return Page();
        }

        try
        {
            if (id is null or <= 0)
            {
                var createdId = await _repository.CreateSubscriptionPlanAsync(Input);
                TempData.SetSuccess("Subscription plan created.");
                return RedirectToPage(new { id = createdId });
            }

            await _repository.UpdateSubscriptionPlanAsync(id.Value, Input);
            TempData.SetSuccess("Subscription plan updated. Organizations on this plan pick up feature changes immediately.");
            return RedirectToPage(new { id });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            TempData.SetError(ex.Message);
            return Page();
        }
    }
}
