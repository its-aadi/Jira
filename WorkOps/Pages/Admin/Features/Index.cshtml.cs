using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Admin.Features;

[Authorize(Policy = WorkOpsAuthPolicies.OrgsManage)]
public class IndexModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public IndexModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    public IReadOnlyList<AppFeatureItem> Features { get; private set; } = [];

    public async Task OnGetAsync()
    {
        ViewData["LeftNav"] = "adminFeatures";
        Features = await _repository.GetAppFeaturesAsync();
    }

    public async Task<IActionResult> OnPostToggleAsync(string code, bool defaultEnabled, bool isActive)
    {
        ViewData["LeftNav"] = "adminFeatures";
        try
        {
            await _repository.UpdateAppFeatureAsync(code, defaultEnabled, isActive);
            TempData.SetSuccess("Feature defaults updated.");
        }
        catch (InvalidOperationException ex)
        {
            TempData.SetError(ex.Message);
        }

        return RedirectToPage();
    }
}
