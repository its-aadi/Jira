using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Projects;

[Authorize(Policy = WorkOpsAuthPolicies.ReportsView)]
public class ReportsModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public ReportsModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    public ProjectForEdit? Project { get; private set; }

    public SprintSummary? ActiveSprint { get; private set; }

    public IReadOnlyList<BurndownPoint> Burndown { get; private set; } = [];

    public IReadOnlyList<VelocityPoint> Velocity { get; private set; } = [];

    public string BackNavigationUrl { get; private set; } = "/";

    public async Task<IActionResult> OnGetAsync(int id)
    {
        if (await _repository.ForbidUnlessFeatureAsync(this, AppFeatureCodes.Reports) is { } blocked)
        {
            return blocked;
        }

        var project = await _repository.GetProjectForEditAsync(id);
        if (project is null)
        {
            return NotFound();
        }

        Project = project;
        BackNavigationUrl = BackNavigationExtensions.ResolveForProject(this, id);
        Velocity = await _repository.GetProjectVelocityAsync(id);

        var sprints = await _repository.GetProjectSprintsAsync(id);
        ActiveSprint = sprints.FirstOrDefault(s =>
            string.Equals(s.Status, SprintStatusExtensions.Active, StringComparison.Ordinal))
            ?? sprints.FirstOrDefault(s =>
                string.Equals(s.Status, SprintStatusExtensions.Closed, StringComparison.Ordinal));

        if (ActiveSprint is not null)
        {
            Burndown = await _repository.GetSprintBurndownAsync(ActiveSprint.Id);
        }

        return Page();
    }
}
