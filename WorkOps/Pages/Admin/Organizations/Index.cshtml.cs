using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Admin.Organizations;

[Authorize(Policy = WorkOpsAuthPolicies.OrgsManage)]
public class IndexModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public IndexModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    public IReadOnlyList<OrganizationListItem> Organizations { get; private set; } = [];

    [BindProperty(SupportsGet = true)]
    public string? Status { get; set; }

    public async Task OnGetAsync()
    {
        ViewData["LeftNav"] = "adminOrgs";
        var status = string.IsNullOrWhiteSpace(Status) ? null : Status.Trim();
        if (status is not null
            && !string.Equals(status, OrganizationStatuses.Pending, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(status, OrganizationStatuses.Active, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(status, OrganizationStatuses.Rejected, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(status, OrganizationStatuses.Suspended, StringComparison.OrdinalIgnoreCase))
        {
            status = null;
        }

        Status = status;
        Organizations = await _repository.GetOrganizationsAsync(status);
    }

    public async Task<IActionResult> OnPostApproveAsync(int id)
    {
        ViewData["LeftNav"] = "adminOrgs";
        try
        {
            await _repository.ApproveOrganizationAsync(id);
            TempData.SetSuccess("Organization approved. Org admin account created.");
        }
        catch (InvalidOperationException ex)
        {
            TempData.SetError(ex.Message);
        }

        return RedirectToPage(new { status = Status });
    }

    public async Task<IActionResult> OnPostRejectAsync(int id, string? rejectionNote)
    {
        ViewData["LeftNav"] = "adminOrgs";
        try
        {
            await _repository.RejectOrganizationAsync(id, rejectionNote);
            TempData.SetSuccess("Organization rejected.");
        }
        catch (InvalidOperationException ex)
        {
            TempData.SetError(ex.Message);
        }

        return RedirectToPage(new { status = Status });
    }
}
