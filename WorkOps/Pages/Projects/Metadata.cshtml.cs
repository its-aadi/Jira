using System.ComponentModel.DataAnnotations;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Projects;

[Authorize(Policy = WorkOpsAuthPolicies.ProjectsManage)]
public class MetadataModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public MetadataModel(IWorkOpsRepository repository) => _repository = repository;

    public ProjectForEdit? Project { get; private set; }
    public IReadOnlyList<LabelItem> Labels { get; private set; } = [];
    public IReadOnlyList<ComponentItem> Components { get; private set; } = [];
    public IReadOnlyList<VersionItem> Versions { get; private set; } = [];

    [BindProperty]
    public string NewLabelName { get; set; } = string.Empty;

    [BindProperty]
    public string NewLabelColor { get; set; } = "#6B778C";

    [BindProperty]
    public string NewComponentName { get; set; } = string.Empty;

    [BindProperty]
    public string NewComponentDescription { get; set; } = string.Empty;

    [BindProperty]
    public string NewVersionName { get; set; } = string.Empty;

    public string BackNavigationUrl { get; private set; } = "/";

    public async Task<IActionResult> OnGetAsync(int id)
    {
        Project = await _repository.GetProjectForEditAsync(id);
        if (Project is null) return NotFound();
        BackNavigationUrl = BackNavigationExtensions.ResolveForProject(this, id);
        await LoadListsAsync(id);
        return Page();
    }

    public async Task<IActionResult> OnPostAddLabelAsync(int id)
    {
        if (string.IsNullOrWhiteSpace(NewLabelName)) return RedirectToPage(new { id });
        await _repository.CreateLabelAsync(id, NewLabelName.Trim(), NewLabelColor);
        TempData.SetSuccess("Label created.");
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostAddComponentAsync(int id)
    {
        if (string.IsNullOrWhiteSpace(NewComponentName)) return RedirectToPage(new { id });
        await _repository.CreateComponentAsync(id, NewComponentName.Trim(), NewComponentDescription);
        TempData.SetSuccess("Component created.");
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostAddVersionAsync(int id)
    {
        if (string.IsNullOrWhiteSpace(NewVersionName)) return RedirectToPage(new { id });
        await _repository.CreateVersionAsync(id, NewVersionName.Trim(), null);
        TempData.SetSuccess("Version created.");
        return RedirectToPage(new { id });
    }

    private async Task LoadListsAsync(int id)
    {
        Labels = await _repository.GetProjectLabelsAsync(id);
        Components = await _repository.GetProjectComponentsAsync(id);
        Versions = await _repository.GetProjectVersionsAsync(id);
    }
}
