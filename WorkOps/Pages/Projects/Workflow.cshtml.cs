using System.Text.Json;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Projects;

[Authorize(Policy = WorkOpsAuthPolicies.ProjectsManage)]
public class WorkflowModel : PageModel
{
    private readonly IWorkOpsRepository _repository;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public WorkflowModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    public ProjectForEdit? Project { get; private set; }
    public ProjectWorkflowConfig Workflow { get; private set; } = ProjectWorkflowConfig.CreateDefault();

    [BindProperty]
    public string WorkflowJson { get; set; } = string.Empty;

    public string BackNavigationUrl { get; private set; } = "/";

    public async Task<IActionResult> OnGetAsync(int id)
    {
        Project = await _repository.GetProjectForEditAsync(id);
        if (Project is null)
        {
            return NotFound();
        }

        BackNavigationUrl = BackNavigationExtensions.ResolveForProject(this, id);
        Workflow = await _repository.GetProjectWorkflowAsync(id);
        WorkflowJson = JsonSerializer.Serialize(Workflow, JsonOptions);
        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync(int id)
    {
        Project = await _repository.GetProjectForEditAsync(id);
        if (Project is null)
        {
            return NotFound();
        }

        if (string.IsNullOrWhiteSpace(WorkflowJson))
        {
            ModelState.AddModelError(nameof(WorkflowJson), "Workflow payload is required.");
            Workflow = await _repository.GetProjectWorkflowAsync(id);
            WorkflowJson = JsonSerializer.Serialize(Workflow, JsonOptions);
            BackNavigationUrl = BackNavigationExtensions.ResolveForProject(this, id);
            return Page();
        }

        ProjectWorkflowConfig? config;
        try
        {
            config = JsonSerializer.Deserialize<ProjectWorkflowConfig>(WorkflowJson, JsonOptions);
        }
        catch (JsonException)
        {
            ModelState.AddModelError(nameof(WorkflowJson), "Workflow format is invalid.");
            Workflow = await _repository.GetProjectWorkflowAsync(id);
            WorkflowJson = JsonSerializer.Serialize(Workflow, JsonOptions);
            BackNavigationUrl = BackNavigationExtensions.ResolveForProject(this, id);
            return Page();
        }

        await _repository.SaveProjectWorkflowAsync(id, config ?? ProjectWorkflowConfig.CreateDefault());
        TempData.SetSuccess("Workflow updated for this project.");
        return RedirectToPage(new { id });
    }
}
