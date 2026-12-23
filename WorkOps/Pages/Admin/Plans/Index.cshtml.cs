using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Admin.Plans;

[Authorize(Policy = WorkOpsAuthPolicies.OrgsManage)]
public class IndexModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public IndexModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    public IReadOnlyList<SubscriptionPlanItem> Plans { get; private set; } = [];

    public async Task OnGetAsync()
    {
        ViewData["LeftNav"] = "adminPlans";
        Plans = await _repository.GetSubscriptionPlansAsync();
    }
}
