using System.ComponentModel.DataAnnotations;
using System.Text;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Admin;

[Authorize(Policy = WorkOpsAuthPolicies.UsersManage)]
public class AuditExportModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public AuditExportModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    [BindProperty]
    public AuditExportInput Input { get; set; } = new();

    public IReadOnlyList<AuditEventSummary> Activity { get; private set; } = [];

    public string? ResolvedIssueKey { get; private set; }

    public void OnGet()
    {
        ViewData["LeftNav"] = "adminUsers";
    }

    public async Task<IActionResult> OnPostAsync()
    {
        ViewData["LeftNav"] = "adminUsers";

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var issueKey = Input.IssueKey.Trim().ToUpperInvariant();
        var issueId = await _repository.ResolveIssueIdByKeyAsync(issueKey);
        if (issueId is null)
        {
            ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.IssueKey)}", "Issue key was not found.");
            return Page();
        }

        ResolvedIssueKey = issueKey;
        Activity = await _repository.GetIssueActivityAsync(issueId.Value, Input.Take <= 0 ? 50 : Math.Min(Input.Take, 500));
        return Page();
    }

    public async Task<IActionResult> OnPostExportAsync()
    {
        if (!ModelState.IsValid)
        {
            ViewData["LeftNav"] = "adminUsers";
            return Page();
        }

        var issueKey = Input.IssueKey.Trim().ToUpperInvariant();
        var issueId = await _repository.ResolveIssueIdByKeyAsync(issueKey);
        if (issueId is null)
        {
            ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.IssueKey)}", "Issue key was not found.");
            ViewData["LeftNav"] = "adminUsers";
            return Page();
        }

        var activity = await _repository.GetIssueActivityAsync(issueId.Value, Input.Take <= 0 ? 50 : Math.Min(Input.Take, 500));
        var csv = BuildCsv(activity);
        var fileName = $"{issueKey}-activity-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv";
        return File(Encoding.UTF8.GetBytes(csv), "text/csv", fileName);
    }

    private static string BuildCsv(IReadOnlyList<AuditEventSummary> activity)
    {
        var sb = new StringBuilder();
        sb.AppendLine("When (UTC),Actor,Action,Description,Field,Old value,New value");
        foreach (var e in activity)
        {
            sb.Append(Csv(e.CreatedUtc.ToString("yyyy-MM-dd HH:mm:ss")));
            sb.Append(',');
            sb.Append(Csv(e.ActorName ?? string.Empty));
            sb.Append(',');
            sb.Append(Csv(e.ActionType));
            sb.Append(',');
            sb.Append(Csv(e.Description));
            sb.Append(',');
            sb.Append(Csv(e.FieldName ?? string.Empty));
            sb.Append(',');
            sb.Append(Csv(e.OldValue ?? string.Empty));
            sb.Append(',');
            sb.Append(Csv(e.NewValue ?? string.Empty));
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string Csv(string value)
    {
        if (value.Contains('"') || value.Contains(',') || value.Contains('\n') || value.Contains('\r'))
        {
            return $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }

        return value;
    }

    public sealed class AuditExportInput
    {
        [Required, StringLength(32)]
        [Display(Name = "Issue key")]
        public string IssueKey { get; set; } = string.Empty;

        [Range(1, 500)]
        [Display(Name = "Maximum events")]
        public int Take { get; set; } = 50;
    }
}
