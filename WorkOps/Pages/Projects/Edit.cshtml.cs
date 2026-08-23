using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Projects;

[Authorize(Policy = WorkOpsAuthPolicies.ProjectsManage)]
public class EditModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public EditModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    [BindProperty]
    public ProjectUpdateInput Input { get; set; } = new();

    public IReadOnlyList<string> DeliveryModels => DeliveryModelExtensions.AllTokens;

    public string ProjectKey { get; private set; } = string.Empty;

    public string BackNavigationUrl { get; private set; } = "/";

    public int ProjectId { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var project = await _repository.GetProjectForEditAsync(id);
        if (project is null)
        {
            return NotFound();
        }

        ProjectId = id;
        ProjectKey = project.Key;
        BackNavigationUrl = BackNavigationExtensions.ResolveForProject(this, id);
        Input = new ProjectUpdateInput
        {
            Name = project.Name,
            Description = project.Description,
            Lead = project.Lead,
            DeliveryModel = project.DeliveryModel
        };

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int id)
    {
        ProjectId = id;
        if (!DeliveryModelExtensions.AllTokens.Contains(Input.DeliveryModel, StringComparer.Ordinal))
        {
            ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.DeliveryModel)}", "Select a valid delivery model.");
        }

        if (!ModelState.IsValid)
        {
            var p = await _repository.GetProjectForEditAsync(id);
            ProjectKey = p?.Key ?? string.Empty;
            BackNavigationUrl = BackNavigationExtensions.ResolveForProject(this, id);
            return Page();
        }

        try
        {
            await _repository.UpdateProjectAsync(id, Input);
            TempData.SetSuccess("Project updated successfully.");
        }
        catch (InvalidOperationException)
        {
            TempData.SetError("Project was not found or could not be updated.");
            return NotFound();
        }

        return RedirectToPage("/Projects/Details", new { id });
    }
}
