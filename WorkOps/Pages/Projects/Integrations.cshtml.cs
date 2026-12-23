using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using WorkOps.Models;
using WorkOps.Options;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Projects;

[Authorize(Policy = WorkOpsAuthPolicies.ProjectsManage)]
public class IntegrationsModel : PageModel
{
    public const string GitHubProvider = "GitHub";

    private readonly IWorkOpsRepository _repository;
    private readonly GitHubOptions _githubOptions;

    public IntegrationsModel(IWorkOpsRepository repository, IOptions<GitHubOptions> githubOptions)
    {
        _repository = repository;
        _githubOptions = githubOptions.Value;
    }

    public bool GitHubIntegrationAvailable => _githubOptions.IsConfigured;

    public bool GitHubIntegrationEnabled => _githubOptions.Enabled;

    public ProjectForEdit? Project { get; private set; }

    public ProjectIntegration? Integration { get; private set; }

    public int ExternalLinkCount { get; private set; }

    [BindProperty]
    public IntegrationInput Input { get; set; } = new();

    public string BackNavigationUrl { get; private set; } = "/";

    public async Task<IActionResult> OnGetAsync(int id)
    {
        if (await _repository.ForbidUnlessFeatureAsync(this, AppFeatureCodes.Integrations) is { } blocked)
        {
            return blocked;
        }

        var project = await _repository.GetProjectForEditAsync(id);
        if (project is null)
        {
            return NotFound();
        }

        await LoadAsync(project);
        BackNavigationUrl = BackNavigationExtensions.ResolveForProject(this, id);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int id)
    {
        if (await _repository.ForbidUnlessFeatureAsync(this, AppFeatureCodes.Integrations) is { } blocked)
        {
            return blocked;
        }

        var project = await _repository.GetProjectForEditAsync(id);
        if (project is null)
        {
            return NotFound();
        }

        Input.ProjectId = id;

        if (!GitHubIntegrationEnabled)
        {
            ModelState.AddModelError(string.Empty, "GitHub integration is disabled. Set GitHub:Enabled to true in configuration.");
            await LoadAsync(project);
            BackNavigationUrl = BackNavigationExtensions.ResolveForProject(this, id);
            return Page();
        }

        if (!ModelState.IsValid)
        {
            await LoadAsync(project);
            BackNavigationUrl = BackNavigationExtensions.ResolveForProject(this, id);
            return Page();
        }

        var existing = await _repository.GetProjectIntegrationAsync(id, GitHubProvider);
        var webhookSecret = existing?.WebhookSecret;
        if (string.IsNullOrWhiteSpace(webhookSecret))
        {
            webhookSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        }

        await _repository.SaveProjectIntegrationAsync(
            id,
            GitHubProvider,
            Input.RepoFullName.Trim(),
            accessToken: null,
            webhookSecret);

        TempData.SetSuccess("GitHub integration saved.");
        return RedirectToPage(new { id });
    }

    private async Task LoadAsync(ProjectForEdit project)
    {
        Project = project;
        Integration = await _repository.GetProjectIntegrationAsync(project.Id, GitHubProvider);
        Input = new IntegrationInput
        {
            ProjectId = project.Id,
            RepoFullName = Integration?.RepoFullName ?? string.Empty
        };

        ExternalLinkCount = await CountProjectExternalLinksAsync(project.Id);
    }

    private async Task<int> CountProjectExternalLinksAsync(int projectId)
    {
        var issues = await _repository.GetProjectWorkItemsAsync(projectId, new ProjectWorkItemFilter());
        var count = 0;
        foreach (var issue in issues)
        {
            var links = await _repository.GetIssueExternalLinksAsync(issue.Id);
            count += links.Count(l =>
                string.Equals(l.Provider, GitHubProvider, StringComparison.OrdinalIgnoreCase));
        }

        return count;
    }

    public sealed class IntegrationInput
    {
        public int ProjectId { get; set; }

        [Required, StringLength(200)]
        [Display(Name = "GitHub repository")]
        public string RepoFullName { get; set; } = string.Empty;
    }
}
