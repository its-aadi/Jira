using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Projects;

public class IndexModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public IndexModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    public IReadOnlyList<ProjectSummary> Projects { get; private set; } = Array.Empty<ProjectSummary>();

    public async Task OnGetAsync()
    {
        Projects = await _repository.GetProjectsListAsync();
    }
}
