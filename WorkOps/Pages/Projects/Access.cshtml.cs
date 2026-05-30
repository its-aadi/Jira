using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Projects;

[Authorize(Policy = WorkOpsAuthPolicies.ProjectsManage)]
public class AccessModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public AccessModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    [BindProperty(SupportsGet = true)]
    public int? ProjectId { get; set; }

    [BindProperty]
    public ProjectTeamAccessInput Input { get; set; } = new();

    public ProjectAccessPageData PageData { get; private set; } = new();

    public bool HasSelectedProject => ProjectId is > 0;

    private async Task LoadManageableProjectsAsync()
    {
        var manageableProjects = await _repository.GetProjectLookupAsync();
        PageData = new ProjectAccessPageData
        {
            ManageableProjects = manageableProjects,
            Users = []
        };
    }

    private async Task LoadAsync(int projectId)
    {
        PageData = await _repository.GetProjectAccessPageDataAsync(projectId);
    }

    private async Task LoadInputForProjectAsync(int projectId)
    {
        Input.ProjectId = projectId;
        Input.UserIds = (await _repository.GetProjectAssignableTeamUserIdsAsync(projectId)).ToList();
    }

    public async Task<IActionResult> OnGetAsync()
    {
        ViewData["LeftNav"] = "projectAccess";
        await LoadManageableProjectsAsync();

        if (PageData.ManageableProjects.Count == 0)
        {
            return Page();
        }

        if (ProjectId is not int selectedProjectId || selectedProjectId <= 0)
        {
            return Page();
        }

        if (!PageData.ManageableProjects.Any(p => p.Id == selectedProjectId))
        {
            return NotFound();
        }

        await LoadAsync(selectedProjectId);
        await LoadInputForProjectAsync(selectedProjectId);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        ViewData["LeftNav"] = "projectAccess";

        if (Input.ProjectId <= 0)
        {
            ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.ProjectId)}", "Select a project first.");
            await LoadManageableProjectsAsync();
            return Page();
        }

        try
        {
            await LoadAsync(Input.ProjectId);
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            await LoadManageableProjectsAsync();
            return Page();
        }

        if (PageData.ManageableProjects.Count == 0)
        {
            ModelState.AddModelError(string.Empty, "You do not manage any projects.");
            return Page();
        }

        if (!PageData.ManageableProjects.Any(p => p.Id == Input.ProjectId))
        {
            ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.ProjectId)}", "Select a valid project.");
        }

        if (!ModelState.IsValid)
        {
            ProjectId = Input.ProjectId;
            return Page();
        }

        try
        {
            await _repository.UpdateProjectTeamAccessAsync(Input.ProjectId, Input.UserIds ?? []);
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            TempData.SetError(ex.Message);
            ProjectId = Input.ProjectId;
            return Page();
        }

        TempData.SetSuccess((Input.UserIds?.Count ?? 0) == 0
            ? "Assignable users were removed. Project lead and admins still have access."
            : "Project access updated.");
        return RedirectToPage(new { projectId = Input.ProjectId });
    }
}
