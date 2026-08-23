using ClosedXML.Excel;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages.Projects;

public class WorkItemsModel : PageModel
{
    private readonly IWorkOpsRepository _repository;

    public WorkItemsModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    [BindProperty(SupportsGet = true)]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Status { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? IssueType { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Priority { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Assignee { get; set; }

    public ProjectForEdit? Project { get; private set; }

    public IReadOnlyList<IssueSummary> Issues { get; private set; } = Array.Empty<IssueSummary>();

    public ProjectWorkflowConfig Workflow { get; private set; } = ProjectWorkflowConfig.CreateDefault();

    public IReadOnlyList<string> StatusOptions { get; private set; } = IssueStatusExtensions.AllTokens;

    public IReadOnlyList<string> TypeOptions => IssueTypeExtensions.AllTokens;

    public IReadOnlyList<string> PriorityOptions => IssuePriorityExtensions.AllTokens;

    public string FormatStatus(string s) =>
        Workflow.Statuses.FirstOrDefault(x => string.Equals(x.Key, s, StringComparison.OrdinalIgnoreCase))?.Label
        ?? IssueStatusExtensions.ToLabel(s);

    public string BackNavigationUrl { get; private set; } = "/";

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var project = await _repository.GetProjectForEditAsync(id);
        if (project is null)
        {
            return NotFound();
        }

        Project = project;
        BackNavigationUrl = BackNavigationExtensions.ResolveForProject(this, id);
        Workflow = await _repository.GetProjectWorkflowAsync(id);
        StatusOptions = Workflow.Statuses.Select(s => s.Key).ToList();

        var filter = new ProjectWorkItemFilter
        {
            Search = Search,
            Status = Status,
            IssueType = IssueType,
            Priority = Priority,
            Assignee = Assignee
        };
        Issues = await _repository.GetProjectWorkItemsAsync(id, filter);
        return Page();
    }

    public async Task<IActionResult> OnGetExportAsync(int id)
    {
        var project = await _repository.GetProjectForEditAsync(id);
        if (project is null)
        {
            return NotFound();
        }

        var filter = new ProjectWorkItemFilter
        {
            Search = Search,
            Status = Status,
            IssueType = IssueType,
            Priority = Priority,
            Assignee = Assignee
        };
        var issues = await _repository.GetProjectWorkItemsAsync(id, filter);
        var workflow = await _repository.GetProjectWorkflowAsync(id);
        var statusLabels = workflow.Statuses.ToDictionary(s => s.Key, s => s.Label, StringComparer.OrdinalIgnoreCase);

        const int colCount = 8;
        const string sheetName = "Work items";
        const string excelMime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(sheetName);

        var titleRange = ws.Range(1, 1, 1, colCount);
        titleRange.Merge();
        var titleCell = ws.Cell(1, 1);
        titleCell.SetValue($"Work items — {project.Name} ({project.Key})");
        titleCell.Style.Font.SetBold();
        titleCell.Style.Font.SetFontSize(14);
        titleCell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        titleCell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        titleCell.Style.Fill.SetBackgroundColor(XLColor.FromHtml("#F3F4F6"));
        titleCell.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        ws.Row(1).Height = 30;

        var headers = new[] { "SrNo.", "Key", "Type", "Title", "Status", "Priority", "Assignee", "Updated (UTC)" };
        for (var c = 0; c < colCount; c++)
        {
            ws.Cell(2, c + 1).SetValue(headers[c]);
        }

        var headerRow = ws.Range(2, 1, 2, colCount);
        headerRow.Style.Font.SetBold();
        headerRow.Style.Font.SetFontColor(XLColor.Black);
        headerRow.Style.Fill.SetBackgroundColor(XLColor.White);
        headerRow.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left);
        headerRow.Style.Border.BottomBorder = XLBorderStyleValues.Thick;
        headerRow.Style.Border.SetBottomBorderColor(XLColor.Black);

        var r = 3;
        var serial = 1;
        foreach (var i in issues)
        {
            ws.Cell(r, 1).SetValue(serial);
            serial++;
            ws.Cell(r, 2).SetValue(i.IssueKey);
            ws.Cell(r, 3).SetValue(i.IssueType);
            ws.Cell(r, 4).SetValue(i.Title);
            ws.Cell(r, 5).SetValue(statusLabels.TryGetValue(i.Status, out var label) ? label : IssueStatusExtensions.ToLabel(i.Status));
            ws.Cell(r, 6).SetValue(i.Priority);
            ws.Cell(r, 7).SetValue(i.Assignee ?? string.Empty);
            var updated = i.UpdatedUtc;
            if (updated.Kind == DateTimeKind.Unspecified)
            {
                updated = DateTime.SpecifyKind(updated, DateTimeKind.Utc);
            }

            var dtCell = ws.Cell(r, 8);
            dtCell.SetValue(updated);
            dtCell.Style.DateFormat.Format = "yyyy-mm-dd hh:mm;@";
            r++;
        }

        var lastDataRow = r - 1;
        if (lastDataRow >= 2)
        {
            ws.Range(2, 1, lastDataRow, colCount).SetAutoFilter();
        }

        ws.SheetView.FreezeRows(2);
        ws.Columns(1, colCount).AdjustToContents(1, Math.Max(lastDataRow, 2));

        using var stream = new MemoryStream();
        wb.SaveAs(stream);
        var fileName = $"{project.Key}-work-items-{DateTime.UtcNow:yyyyMMdd-HHmmss}.xlsx";
        return File(stream.ToArray(), excelMime, fileName);
    }
}
