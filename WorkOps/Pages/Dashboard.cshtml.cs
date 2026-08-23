using System.Text.Json;
using WorkOps.Models;
using WorkOps.Services;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace WorkOps.Pages;

public class DashboardModel : PageModel
{
    private readonly IWorkOpsRepository _repository;
    private static readonly JsonSerializerOptions ChartJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public DashboardModel(IWorkOpsRepository repository)
    {
        _repository = repository;
    }

    public WorkspaceDashboard Workspace { get; private set; } = null!;
    public WorkspaceDashboardKpis Kpis => Workspace.Kpis;
    public DashboardPersona Persona { get; private set; }

    public string OpenDoneChartJson { get; private set; } = "{}";
    public string StatusChartJson { get; private set; } = "{}";
    public string PriorityChartJson { get; private set; } = "{}";
    public string IssueTypeChartJson { get; private set; } = "{}";
    public string ProjectShareChartJson { get; private set; } = "{}";
    public string AssigneeOpenChartJson { get; private set; } = "{}";
    public string ActivityChartJson { get; private set; } = "{}";
    public string MyStatusChartJson { get; private set; } = "{}";
    public string MyPriorityChartJson { get; private set; } = "{}";
    public string MyIssueTypeChartJson { get; private set; } = "{}";
    public string MyProjectChartJson { get; private set; } = "{}";
    public string MyOpenDoneChartJson { get; private set; } = "{}";
    public string MyDueChartJson { get; private set; } = "{}";
    public string MyActivityChartJson { get; private set; } = "{}";
    public string UsersByRoleChartJson { get; private set; } = "{}";
    public string ProjectBreakdownChartJson { get; private set; } = "{}";

    public async Task OnGetAsync()
    {
        Persona = ResolvePersona();
        Workspace = await _repository.GetWorkspaceDashboardAsync(null, null, User.IsAdmin());

        OpenDoneChartJson = SerializeChart(["Open", "Done"], [Kpis.OpenIssues, Kpis.DoneIssues]);
        StatusChartJson = SerializeNamedCounts(Kpis.StatusCounts);
        PriorityChartJson = SerializeNamedCounts(Kpis.PriorityCounts);
        IssueTypeChartJson = SerializeNamedCounts(Kpis.IssueTypeCounts);
        ProjectShareChartJson = SerializeNamedCounts(Kpis.ProjectShareCounts);
        AssigneeOpenChartJson = SerializeNamedCounts(Kpis.AssigneeOpenCounts);
        ActivityChartJson = SerializeNamedCounts(Kpis.ActivityByWeek);
        MyStatusChartJson = SerializeNamedCounts(Kpis.MyStatusCounts);
        MyPriorityChartJson = SerializeNamedCounts(Kpis.MyPriorityCounts);
        MyIssueTypeChartJson = SerializeNamedCounts(Kpis.MyIssueTypeCounts);
        MyProjectChartJson = SerializeNamedCounts(Kpis.MyProjectCounts);
        MyOpenDoneChartJson = SerializeChart(["Open", "Done"], [Kpis.AssignedToMeOpen, Kpis.AssignedToMeDone]);
        MyDueChartJson = SerializeNamedCounts(Kpis.MyDueBreakdown);
        MyActivityChartJson = SerializeNamedCounts(Kpis.MyActivityByWeek);
        UsersByRoleChartJson = SerializeNamedCounts(Kpis.UsersByRole);
        ProjectBreakdownChartJson = JsonSerializer.Serialize(new
        {
            labels = Kpis.ProjectBreakdowns.Select(p => p.ProjectKey).ToArray(),
            open = Kpis.ProjectBreakdowns.Select(p => p.OpenCount).ToArray(),
            done = Kpis.ProjectBreakdowns.Select(p => p.DoneCount).ToArray()
        }, ChartJsonOptions);
    }

    public string FormatStatus(string status) => IssueStatusExtensions.ToLabel(status);

    private DashboardPersona ResolvePersona()
    {
        if (User.IsAdmin())
        {
            return DashboardPersona.Admin;
        }

        if (User.CanManageProjects())
        {
            return DashboardPersona.ProjectAdmin;
        }

        if (User.CanEditWorkItems())
        {
            return DashboardPersona.Contributor;
        }

        return DashboardPersona.Reader;
    }

    private static string SerializeChart(string[] labels, int[] values)
        => JsonSerializer.Serialize(new { labels, values }, ChartJsonOptions);

    private static string SerializeNamedCounts(IReadOnlyList<NamedCount> counts)
        => SerializeChart(
            counts.Select(c => c.Name).ToArray(),
            counts.Select(c => c.Count).ToArray());
}
