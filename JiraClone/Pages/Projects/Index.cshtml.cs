using JiraClone.Models;
using JiraClone.Services;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JiraClone.Pages.Projects;

public class IndexModel : PageModel
{
    private readonly IJiraRepository _repository;

    public IndexModel(IJiraRepository repository)
    {
        _repository = repository;
    }

    public IReadOnlyList<ProjectSummary> Projects { get; private set; } = Array.Empty<ProjectSummary>();

    public async Task OnGetAsync()
    {
        Projects = await _repository.GetProjectsListAsync();
    }
}
