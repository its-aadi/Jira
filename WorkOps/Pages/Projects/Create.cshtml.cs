using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Projects;

[Authorize(Policy = WorkOpsAuthPolicies.ProjectsManage)]
public class CreateModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public CreateModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    [BindProperty]
    public ProjectCreateInput Input { get; set; } = new();

    public IReadOnlyList<string> DeliveryModels => DeliveryModelExtensions.AllTokens;

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!DeliveryModelExtensions.AllTokens.Contains(Input.DeliveryModel, StringComparer.Ordinal))
        {
            ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.DeliveryModel)}", "Select a valid delivery model.");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        try
        {
            var projectId = await _repository.CreateProjectAsync(Input);
            TempData.SetSuccess("Project created successfully.");
            return RedirectToPage("/Projects/Details", new { id = projectId });
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.Key)}", ex.Message);
            TempData.SetError(ex.Message);
            return Page();
        }
    }
}
