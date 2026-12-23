using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace WorkOps.Pages.Admin.Organizations;

[Authorize(Policy = WorkOpsAuthPolicies.OrgsManage)]
public class DetailModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public DetailModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    public OrganizationDetail Organization { get; private set; } = null!;
    public IReadOnlyList<OrgFeatureEntitlementItem> FeatureEntitlements { get; private set; } = [];
    public IReadOnlyList<SelectListItem> PlanOptions { get; private set; } = [];

    [BindProperty]
    public int SelectedPlanId { get; set; }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        ViewData["LeftNav"] = "adminOrgs";
        var org = await _repository.GetOrganizationAsync(id);
        if (org is null)
        {
            return NotFound();
        }

        Organization = org;
        FeatureEntitlements = await _repository.GetOrgFeatureEntitlementsAsync(id);
        SelectedPlanId = org.PlanId ?? 0;
        await LoadPlanOptionsAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostApproveAsync(int id)
    {
        try
        {
            await _repository.ApproveOrganizationAsync(id);
            TempData.SetSuccess("Organization approved. Org admin account created.");
        }
        catch (InvalidOperationException ex)
        {
            TempData.SetError(ex.Message);
        }

        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostRejectAsync(int id, string? rejectionNote)
    {
        try
        {
            await _repository.RejectOrganizationAsync(id, rejectionNote);
            TempData.SetSuccess("Organization rejected.");
        }
        catch (InvalidOperationException ex)
        {
            TempData.SetError(ex.Message);
        }

        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostSuspendAsync(int id)
    {
        try
        {
            await _repository.SetOrganizationStatusAsync(id, OrganizationStatuses.Suspended);
            TempData.SetSuccess("Organization suspended.");
        }
        catch (InvalidOperationException ex)
        {
            TempData.SetError(ex.Message);
        }

        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostReactivateAsync(int id)
    {
        try
        {
            await _repository.SetOrganizationStatusAsync(id, OrganizationStatuses.Active);
            TempData.SetSuccess("Organization reactivated.");
        }
        catch (InvalidOperationException ex)
        {
            TempData.SetError(ex.Message);
        }

        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostSetPlanAsync(int id)
    {
        try
        {
            await _repository.SetOrganizationPlanAsync(id, SelectedPlanId);
            TempData.SetSuccess("Organization plan updated. Feature access now follows the plan (overrides cleared).");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            TempData.SetError(ex.Message);
        }

        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostEnterContextAsync(int id)
    {
        var org = await _repository.GetOrganizationAsync(id);
        if (org is null)
        {
            return NotFound();
        }

        if (!string.Equals(org.Status, OrganizationStatuses.Active, StringComparison.OrdinalIgnoreCase))
        {
            TempData.SetError("Only active organizations can be entered.");
            return RedirectToPage(new { id });
        }

        Response.Cookies.Append(AuthCookies.OrgContext, id.ToString(), new CookieOptions
        {
            HttpOnly = true,
            Secure = Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            IsEssential = true
        });

        TempData.SetSuccess($"Now viewing as organization: {org.Name}");
        return RedirectToPage("/Dashboard");
    }

    public IActionResult OnPostExitContext()
    {
        Response.Cookies.Delete(AuthCookies.OrgContext, new CookieOptions { Path = "/" });
        TempData.SetSuccess("Exited organization context.");
        return RedirectToPage("/Admin/Organizations/Index");
    }

    private async Task LoadPlanOptionsAsync()
    {
        var plans = await _repository.GetSubscriptionPlansAsync(activeOnly: false);
        PlanOptions = plans
            .Select(p => new SelectListItem
            {
                Value = p.Id.ToString(),
                Text = $"{p.Name} ({p.Code})" + (p.IsActive ? "" : " — inactive"),
                Selected = p.Id == SelectedPlanId
            })
            .ToList();
    }
}
