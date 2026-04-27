using JiraClone.Models;
using JiraClone.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JiraClone.Pages.Projects;

public class EditModel : PageModel
{
    private readonly IJiraRepository _repository;

    public EditModel(IJiraRepository repository)
    {
        _repository = repository;
    }

    [BindProperty]
    public ProjectUpdateInput Input { get; set; } = new();

    public string ProjectKey { get; private set; } = string.Empty;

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
        Input = new ProjectUpdateInput
        {
            Name = project.Name,
            Description = project.Description,
            Lead = project.Lead
        };

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int id)
    {
        ProjectId = id;
        if (!ModelState.IsValid)
        {
            var p = await _repository.GetProjectForEditAsync(id);
            ProjectKey = p?.Key ?? string.Empty;
            return Page();
        }

        try
        {
            await _repository.UpdateProjectAsync(id, Input);
        }
        catch (InvalidOperationException)
        {
            return NotFound();
        }

        return RedirectToPage("/Projects/Index");
    }
}
