using System.ComponentModel.DataAnnotations;

namespace WorkOps.Models;

public enum DashboardPersona
{
    BusinessAdmin,
    Admin,
    ProjectAdmin,
    Contributor,
    Reader
}

public sealed class WorkspaceDashboard
{
    public int TotalIssues { get; init; }
    public List<ProjectSummary> Projects { get; init; } = [];
    public List<BoardColumn> Columns { get; init; } = [];
    public WorkspaceDashboardKpis Kpis { get; init; } = new();
}

public sealed class WorkspaceDashboardKpis
{
    public int ProjectCount { get; init; }
    public int TotalIssues { get; init; }
    public int OpenIssues { get; init; }
    public int DoneIssues { get; init; }
    public IReadOnlyList<NamedCount> StatusCounts { get; init; } = [];
    public IReadOnlyList<NamedCount> PriorityCounts { get; init; } = [];
    public IReadOnlyList<NamedCount> IssueTypeCounts { get; init; } = [];
    public IReadOnlyList<NamedCount> ProjectShareCounts { get; init; } = [];
    public IReadOnlyList<NamedCount> AssigneeOpenCounts { get; init; } = [];
    public IReadOnlyList<NamedCount> ActivityByWeek { get; init; } = [];
    public IReadOnlyList<ProjectIssueBreakdown> ProjectBreakdowns { get; init; } = [];

    public int AssignedToMeOpen { get; init; }
    public int AssignedToMeDone { get; init; }
    public int DueSoonCount { get; init; }
    public int OverdueCount { get; init; }
    public IReadOnlyList<NamedCount> MyStatusCounts { get; init; } = [];
    public IReadOnlyList<NamedCount> MyPriorityCounts { get; init; } = [];
    public IReadOnlyList<NamedCount> MyIssueTypeCounts { get; init; } = [];
    public IReadOnlyList<NamedCount> MyProjectCounts { get; init; } = [];
    public IReadOnlyList<NamedCount> MyDueBreakdown { get; init; } = [];
    public IReadOnlyList<NamedCount> MyActivityByWeek { get; init; } = [];
    public IReadOnlyList<IssueSummary> RecentMyIssues { get; init; } = [];

    public int ActiveUserCount { get; init; }
    public int InactiveUserCount { get; init; }
    public IReadOnlyList<NamedCount> UsersByRole { get; init; } = [];

    /// <summary>Platform KPIs for Business Admin (super admin).</summary>
    public int PendingOrgCount { get; init; }
    public int ActiveOrgCount { get; init; }
    public int SuspendedOrgCount { get; init; }
    public int RejectedOrgCount { get; init; }
    public int TotalOrgCount { get; init; }
    public int PlatformUserCount { get; init; }
    public int PlatformProjectCount { get; init; }
    public int NewOrgsLast30Days { get; init; }
    public int NewOrgsLast7Days { get; init; }
    public int AgingPendingOrgCount { get; init; }
    public int OrgsWithCustomFeatures { get; init; }
    public IReadOnlyList<NamedCount> OrgsByStatus { get; init; } = [];
    public IReadOnlyList<NamedCount> FeatureAdoption { get; init; } = [];
    public IReadOnlyList<NamedCount> NewOrgsByWeek { get; init; } = [];
}

public static class AppFeatureCodes
{
    public const string Timesheets = "Timesheets";
    public const string Trackers = "Trackers";
    public const string SprintBoard = "SprintBoard";
    public const string Integrations = "Integrations";
    public const string Reports = "Reports";
    public const string Automation = "Automation";
}

public static class SubscriptionPlanCodes
{
    public const string Starter = "Starter";
    public const string Growth = "Growth";
    public const string Enterprise = "Enterprise";
}

public sealed class AppFeatureItem
{
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public bool DefaultEnabled { get; init; }
    public bool IsActive { get; init; } = true;
}

public sealed class OrgFeatureEntitlementItem
{
    public string FeatureCode { get; init; } = string.Empty;
    public string FeatureName { get; init; } = string.Empty;
    public string? Description { get; init; }
    public bool DefaultEnabled { get; init; }
    public bool IsEnabled { get; init; }
    /// <summary>Plan baseline (true when the org's subscription plan includes this feature).</summary>
    public bool IncludedInPlan { get; init; }
    /// <summary><c>Plan</c> when using live plan membership; <c>Override</c> when an org entitlement row exists.</summary>
    public string Source { get; init; } = "Plan";
}

public sealed class SubscriptionPlanItem
{
    public int Id { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public bool IsActive { get; init; } = true;
    public int SortOrder { get; init; }
    public int FeatureCount { get; init; }
    public string? Tagline { get; init; }
    public string? PriceAmount { get; init; }
    public string? PricePeriod { get; init; }
    public string? SeatNote { get; init; }
    public bool IsFeatured { get; init; }
    public string? BadgeText { get; init; }
    public IReadOnlyList<AppFeatureItem> Features { get; init; } = [];
}

public sealed class SubscriptionPlanDetail
{
    public int Id { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public bool IsActive { get; init; } = true;
    public int SortOrder { get; init; }
    public string? Tagline { get; init; }
    public string? PriceAmount { get; init; }
    public string? PricePeriod { get; init; }
    public string? SeatNote { get; init; }
    public bool IsFeatured { get; init; }
    public string? BadgeText { get; init; }
    public IReadOnlyList<string> FeatureCodes { get; init; } = [];
    public IReadOnlyList<AppFeatureItem> Features { get; init; } = [];
}

public sealed class SubscriptionPlanInput
{
    [Required, StringLength(40)]
    public string Code { get; set; } = string.Empty;

    [Required, StringLength(120)]
    public string Name { get; set; } = string.Empty;

    [StringLength(400)]
    public string? Description { get; set; }

    public bool IsActive { get; set; } = true;

    public int SortOrder { get; set; }

    [StringLength(240)]
    [Display(Name = "Tagline")]
    public string? Tagline { get; set; }

    [StringLength(40)]
    [Display(Name = "Price amount")]
    public string? PriceAmount { get; set; }

    [StringLength(40)]
    [Display(Name = "Price period")]
    public string? PricePeriod { get; set; }

    [StringLength(160)]
    [Display(Name = "Seat note")]
    public string? SeatNote { get; set; }

    [Display(Name = "Featured")]
    public bool IsFeatured { get; set; }

    [StringLength(60)]
    [Display(Name = "Badge text")]
    public string? BadgeText { get; set; }

    public List<string> FeatureCodes { get; set; } = [];
}

public sealed class NamedCount
{
    public string Name { get; init; } = string.Empty;
    public int Count { get; init; }
}

public sealed class ProjectIssueBreakdown
{
    public string ProjectKey { get; init; } = string.Empty;
    public string ProjectName { get; init; } = string.Empty;
    public int OpenCount { get; init; }
    public int DoneCount { get; init; }
}

public sealed class ProjectSummary
{
    public int Id { get; set; }
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Lead { get; set; } = string.Empty;
    public string DeliveryModel { get; set; } = DeliveryModelExtensions.Kanban;
    public int OpenIssueCount { get; set; }
    public int DoneIssueCount { get; set; }
}

public sealed class ProjectBoard
{
    public int Id { get; init; }
    public string Key { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Lead { get; init; } = string.Empty;
    public string DeliveryModel { get; init; } = DeliveryModelExtensions.Kanban;
    public List<ProjectContributor> Contributors { get; init; } = [];
    public List<BoardColumn> Columns { get; init; } = [];
    public List<IssueSummary> Backlog { get; init; } = [];
}

/// <summary>Users linked to a project: lead, assignees, reporters, and comment authors (distinct).</summary>
public sealed class ProjectContributor
{
    public int UserId { get; init; }
    public string DisplayName { get; init; } = string.Empty;
}

public sealed class BoardColumn
{
    public string Status { get; init; } = string.Empty;
    public List<IssueSummary> Issues { get; init; } = [];
}

public sealed class IssueSummary
{
    public int Id { get; init; }
    public string IssueKey { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Summary { get; init; } = string.Empty;
    public string ProjectKey { get; init; } = string.Empty;
    public string Priority { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string IssueType { get; init; } = string.Empty;
    public string Assignee { get; init; } = string.Empty;
    public int AssigneeUserId { get; init; }
    public DateTime? StartDate { get; init; }
    public DateTime? EndDate { get; init; }
    public DateTime UpdatedUtc { get; init; }
    public string PriorityLabel => IssuePriorityExtensions.ToLabel(Priority);
    public string PriorityCssClass => IssuePriorityExtensions.ToCssToken(Priority);
}

public sealed class IssueDetails
{
    public int Id { get; init; }
    public string IssueKey { get; init; } = string.Empty;
    public int ProjectId { get; init; }
    public string ProjectKey { get; init; } = string.Empty;
    public string ProjectName { get; init; } = string.Empty;
    public string ProjectDeliveryModel { get; init; } = DeliveryModelExtensions.Kanban;
    public string Title { get; init; } = string.Empty;
    public string Summary { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string IssueType { get; init; } = string.Empty;
    public string Priority { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string Assignee { get; init; } = string.Empty;
    public string Reporter { get; init; } = string.Empty;
    public int? StoryPoints { get; init; }
    public DateTime? StartDate { get; init; }
    public DateTime? EndDate { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime UpdatedUtc { get; init; }
    public List<IssueComment> Comments { get; init; } = [];
    public List<IssueAttachmentSummary> Attachments { get; init; } = [];

    /// <summary>Parent issue (epic for a story, or user story for task/bug), if linked.</summary>
    public int? ParentIssueId { get; init; }
    public string? ParentIssueKey { get; init; }
    public string? ParentTitle { get; init; }
    public string? ParentIssueType { get; init; }
    public DateTime? ParentStartDate { get; init; }
    public DateTime? ParentEndDate { get; init; }

    public List<LinkedIssueRef> ChildIssues { get; init; } = [];
}

public sealed class LinkedIssueRef
{
    public int Id { get; init; }
    public string IssueKey { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string IssueType { get; init; } = string.Empty;
}

public sealed class IssueComment
{
    public int Id { get; init; }
    public string Author { get; init; } = string.Empty;
    public string Body { get; init; } = string.Empty;
    public DateTime CreatedUtc { get; init; }
}

public sealed class IssueAttachmentSummary
{
    public int Id { get; init; }
    public string FileName { get; init; } = string.Empty;
    public string ContentType { get; init; } = "application/octet-stream";
    public long FileSizeBytes { get; init; }
    public DateTime CreatedUtc { get; init; }
    public string UploadedBy { get; init; } = string.Empty;
}

public sealed class IssueAttachmentDownload
{
    public int Id { get; init; }
    public int IssueId { get; init; }
    public string FileName { get; init; } = string.Empty;
    public string ContentType { get; init; } = "application/octet-stream";
    public byte[] Content { get; init; } = [];
}

public sealed class IssueCreateInput : IValidatableObject
{
    [Required]
    [Display(Name = "Project")]
    public int ProjectId { get; set; }

    [Required, StringLength(140)]
    public string Title { get; set; } = string.Empty;

    [Required, StringLength(240)]
    public string Summary { get; set; } = string.Empty;

    [Required]
    public string Description { get; set; } = string.Empty;

    /// <summary>Comma-separated mentioned user ids captured by the mentions editor.</summary>
    public string? MentionedUserIdsCsv { get; set; }

    [Required]
    [Display(Name = "Issue type")]
    public string IssueType { get; set; } = IssueTypeExtensions.Bug;

    [Required]
    public string Priority { get; set; } = IssuePriorityExtensions.Medium;

    [Required]
    public string Status { get; set; } = IssueStatusExtensions.Backlog;

    [Required, StringLength(80)]
    public string Assignee { get; set; } = string.Empty;

    [Required, StringLength(80)]
    public string Reporter { get; set; } = string.Empty;

    [Display(Name = "Story points")]
    [Range(0, 50)]
    public int? StoryPoints { get; set; }

    [Display(Name = "Start date")]
    [DataType(DataType.Date)]
    public DateTime? StartDate { get; set; }

    [Display(Name = "End date")]
    [DataType(DataType.Date)]
    public DateTime? EndDate { get; set; }

    /// <summary>Epic id when <see cref="IssueType"/> is Story; user story id when type is Task or Bug.</summary>
    [Display(Name = "Link to parent")]
    public int? ParentIssueId { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (StartDate.HasValue && EndDate.HasValue && StartDate.Value.Date > EndDate.Value.Date)
        {
            yield return new ValidationResult(
                "End date must be on or after start date.",
                [nameof(StartDate), nameof(EndDate)]);
        }
    }
}

public sealed class ProjectCreateInput
{
    [Required, StringLength(16, MinimumLength = 2)]
    public string Key { get; set; } = string.Empty;

    [Required, StringLength(120)]
    public string Name { get; set; } = string.Empty;

    [Required, StringLength(400)]
    public string Description { get; set; } = string.Empty;

    [Required, StringLength(80)]
    public string Lead { get; set; } = string.Empty;

    [Required]
    [Display(Name = "Delivery model")]
    public string DeliveryModel { get; set; } = DeliveryModelExtensions.Kanban;
}

/// <summary>Project metadata for the edit form (key is read-only in the UI).</summary>
public sealed class ProjectForEdit
{
    public int Id { get; init; }
    public string Key { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Lead { get; init; } = string.Empty;
    public string DeliveryModel { get; init; } = DeliveryModelExtensions.Kanban;
}

public sealed class ProjectWorkflowConfig
{
    public List<WorkflowStatusNode> Statuses { get; init; } = [];
    public List<WorkflowTransitionEdge> Transitions { get; init; } = [];

    public static ProjectWorkflowConfig CreateDefault() => new()
    {
        Statuses =
        [
            new WorkflowStatusNode { Key = IssueStatusExtensions.Backlog, Label = "To do", Category = "todo", X = 120, Y = 160 },
            new WorkflowStatusNode { Key = IssueStatusExtensions.InProgress, Label = "In progress", Category = "in-progress", X = 380, Y = 160 },
            new WorkflowStatusNode { Key = IssueStatusExtensions.InReview, Label = "In review", Category = "in-progress", X = 640, Y = 160 },
            new WorkflowStatusNode { Key = IssueStatusExtensions.Done, Label = "Done", Category = "done", X = 900, Y = 160 }
        ],
        Transitions =
        [
            new WorkflowTransitionEdge { Id = "backlog-inprogress", Name = "Start work", FromStatusKey = IssueStatusExtensions.Backlog, ToStatusKey = IssueStatusExtensions.InProgress },
            new WorkflowTransitionEdge { Id = "inprogress-inreview", Name = "Send for review", FromStatusKey = IssueStatusExtensions.InProgress, ToStatusKey = IssueStatusExtensions.InReview },
            new WorkflowTransitionEdge { Id = "inreview-done", Name = "Approve", FromStatusKey = IssueStatusExtensions.InReview, ToStatusKey = IssueStatusExtensions.Done },
            new WorkflowTransitionEdge { Id = "inreview-inprogress", Name = "Request changes", FromStatusKey = IssueStatusExtensions.InReview, ToStatusKey = IssueStatusExtensions.InProgress }
        ]
    };
}

public sealed class WorkflowStatusNode
{
    [Required, StringLength(48, MinimumLength = 2)]
    public string Key { get; set; } = string.Empty;

    [Required, StringLength(80, MinimumLength = 2)]
    public string Label { get; set; } = string.Empty;

    [StringLength(24)]
    public string Category { get; set; } = "todo";

    /// <summary>Optional designer X coordinate (pixels) for the workflow canvas.</summary>
    public int? X { get; set; }

    /// <summary>Optional designer Y coordinate (pixels) for the workflow canvas.</summary>
    public int? Y { get; set; }
}

public sealed class WorkflowTransitionEdge
{
    [Required, StringLength(64, MinimumLength = 2)]
    public string Id { get; set; } = string.Empty;

    [Required, StringLength(100, MinimumLength = 2)]
    public string Name { get; set; } = string.Empty;

    [Required, StringLength(48, MinimumLength = 2)]
    public string FromStatusKey { get; set; } = string.Empty;

    [Required, StringLength(48, MinimumLength = 2)]
    public string ToStatusKey { get; set; } = string.Empty;

    [StringLength(120)]
    public string? RulesSummary { get; set; }
}

/// <summary>Update payload for an existing project (key cannot be changed).</summary>
public sealed class ProjectUpdateInput
{
    [Required, StringLength(120)]
    public string Name { get; set; } = string.Empty;

    [Required, StringLength(400)]
    public string Description { get; set; } = string.Empty;

    [Required, StringLength(80)]
    [Display(Name = "Lead")]
    public string Lead { get; set; } = string.Empty;

    [Required]
    [Display(Name = "Delivery model")]
    public string DeliveryModel { get; set; } = DeliveryModelExtensions.Kanban;
}

public sealed class ProjectWorkItemFilter
{
    [StringLength(140)]
    public string? Search { get; set; }

    [StringLength(32)]
    public string? Status { get; set; }

    [StringLength(32)]
    public string? IssueType { get; set; }

    [StringLength(32)]
    public string? Priority { get; set; }

    [StringLength(80)]
    public string? Assignee { get; set; }
}

public sealed class UserCreateInput
{
    [Required]
    public string FirstName { get; set; } = string.Empty;

    [Required]
    public string LastName { get; set; } = string.Empty;

    [Required]
    [StringLength(50)]
    public string Designation { get; set; } = string.Empty;

    [Required]
    [EmailAddress]
    public string Email { get; set; } = string.Empty;

    [Required]
    [StringLength(100, MinimumLength = 8)]
    public string Password { get; set; } = string.Empty;

    [Required]
    [StringLength(20)]
    public string Role { get; set; } = UserRoles.DefaultRoleCode;
}

public sealed class UserOnboardingInput
{
    [Required]
    public string FirstName { get; set; } = string.Empty;

    [Required]
    public string LastName { get; set; } = string.Empty;

    [Required]
    [StringLength(50)]
    public string Designation { get; set; } = string.Empty;

    [Required]
    [EmailAddress]
    public string Email { get; set; } = string.Empty;

    [Required]
    [StringLength(100, MinimumLength = 8)]
    public string Password { get; set; } = string.Empty;

    [Required]
    [StringLength(20)]
    public string Role { get; set; } = UserRoles.DefaultRoleCode;

    public List<int> ProjectIds { get; set; } = [];
}

public sealed class UserListItem
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public string Role { get; init; } = UserRoles.DefaultRoleCode;
    public bool IsActive { get; init; }
    public DateTime CreatedUtc { get; init; }
}

/// <summary>User row loaded for admin edit.</summary>
public sealed class UserForAdminEdit
{
    public int Id { get; init; }
    public string FirstName { get; init; } = string.Empty;
    public string LastName { get; init; } = string.Empty;
    public string Designation { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public string Role { get; init; } = UserRoles.DefaultRoleCode;
    public bool IsActive { get; init; }
}

public sealed class UserAdminEditInput
{
    [Required]
    [StringLength(80)]
    public string FirstName { get; set; } = string.Empty;

    [Required]
    [StringLength(80)]
    public string LastName { get; set; } = string.Empty;

    [Required]
    [StringLength(50)]
    public string Designation { get; set; } = string.Empty;

    [Required]
    [EmailAddress]
    public string Email { get; set; } = string.Empty;

    [Required]
    [StringLength(20)]
    public string Role { get; set; } = UserRoles.DefaultRoleCode;

    [Display(Name = "Account active")]
    public bool IsActive { get; set; } = true;

    /// <summary>Leave blank to keep the current password.</summary>
    [StringLength(100)]
    [DataType(DataType.Password)]
    public string? NewPassword { get; set; }
}

public sealed class ProjectAccessPageData
{
    public IReadOnlyList<LookupItem> ManageableProjects { get; init; } = [];
    public IReadOnlyList<LookupItem> Users { get; init; } = [];
}

public sealed class ProjectTeamAccessInput
{
    [Required]
    [Display(Name = "Project")]
    public int ProjectId { get; set; }

    [Display(Name = "People with access")]
    public List<int> UserIds { get; set; } = [];
}

public sealed class ChangePasswordInput
{
    [Required]
    [DataType(DataType.Password)]
    [Display(Name = "Current password")]
    public string CurrentPassword { get; set; } = string.Empty;

    [Required]
    [StringLength(100, MinimumLength = 8)]
    [DataType(DataType.Password)]
    [Display(Name = "New password")]
    public string NewPassword { get; set; } = string.Empty;

    [Required]
    [Compare(nameof(NewPassword), ErrorMessage = "New password and confirmation do not match.")]
    [DataType(DataType.Password)]
    [Display(Name = "Confirm new password")]
    public string ConfirmPassword { get; set; } = string.Empty;
}

public sealed class TimesheetEntryRow
{
    public int Id { get; init; }
    public int? ProjectId { get; init; }
    public string ProjectName { get; init; } = string.Empty;
    public string ProjectLabel { get; init; } = string.Empty;
    public DateTime WorkDate { get; init; }
    public string Task { get; init; } = string.Empty;
    public decimal PlannedHours { get; init; }
    public decimal ActualHours { get; init; }
    public string Status { get; init; } = string.Empty;
    public string Notes { get; init; } = string.Empty;
    public bool IsAdHocProject => ProjectId is null or <= 0;
}

public sealed class DailyTimesheetView
{
    public DateTime WorkDate { get; init; }
    public IReadOnlyList<TimesheetEntryRow> Entries { get; init; } = [];
    public decimal TotalPlannedHours => Entries.Sum(e => e.PlannedHours);
    public decimal TotalActualHours => Entries.Sum(e => e.ActualHours);
}

public sealed class TimesheetLineInput
{
    /// <summary>Registered project id, or 0 when using <see cref="ProjectName"/>.</summary>
    public int ProjectId { get; set; }

    [StringLength(120)]
    public string? ProjectName { get; set; }

    [StringLength(200)]
    public string? Task { get; set; }

    [Range(typeof(decimal), "0", "24")]
    public decimal? PlannedHours { get; set; }

    [Range(typeof(decimal), "0", "24")]
    public decimal? ActualHours { get; set; }

    [StringLength(32)]
    public string? Status { get; set; }

    [StringLength(500)]
    public string? Notes { get; set; }
}

public static class TimesheetStatuses
{
    public const string NotStarted = "Not started";
    public const string InProgress = "In progress";
    public const string Done = "Done";
    public const string Blocked = "Blocked";

    public static IReadOnlyList<string> All { get; } =
    [
        NotStarted,
        InProgress,
        Done,
        Blocked
    ];
}

public sealed class SaveTimesheetInput
{
    [Required]
    [DataType(DataType.Date)]
    public DateTime WorkDate { get; set; }

    public List<TimesheetLineInput> Lines { get; set; } = [];
}

public sealed class TeamTimesheetRow
{
    public int UserId { get; init; }
    public string UserName { get; init; } = string.Empty;
    public string UserEmail { get; init; } = string.Empty;
    public int? ProjectId { get; init; }
    public string ProjectLabel { get; init; } = string.Empty;
    public DateTime WorkDate { get; init; }
    public string Task { get; init; } = string.Empty;
    public decimal PlannedHours { get; init; }
    public decimal ActualHours { get; init; }
    public string Status { get; init; } = string.Empty;
    public string Notes { get; init; } = string.Empty;
}

public sealed class TimesheetExportRow
{
    public DateTime WorkDate { get; init; }
    public string ResourceName { get; init; } = string.Empty;
    public string ProjectLabel { get; init; } = string.Empty;
    public string Task { get; init; } = string.Empty;
    public decimal PlannedHours { get; init; }
    public decimal ActualHours { get; init; }
    public string Status { get; init; } = string.Empty;
    public string Notes { get; init; } = string.Empty;
}

public sealed class TimesheetMissingUser
{
    public int UserId { get; init; }
    public string UserName { get; init; } = string.Empty;
    public string UserEmail { get; init; } = string.Empty;
}

public sealed class TeamTimesheetPageData
{
    public DateTime WorkDate { get; init; }
    public int? ProjectId { get; init; }
    public IReadOnlyList<LookupItem> ProjectOptions { get; init; } = [];
    public IReadOnlyList<TeamTimesheetRow> Entries { get; init; } = [];
    public IReadOnlyList<TimesheetMissingUser> MissingUsers { get; init; } = [];
    public decimal TotalPlannedHours => Entries.Sum(e => e.PlannedHours);
    public decimal TotalActualHours => Entries.Sum(e => e.ActualHours);
}

public static class TeamTimesheetSubmissionStatuses
{
    public const string Missing = "Missing";
    public const string Partial = "Partial";
    public const string Complete = "Complete";

    public static IReadOnlyList<string> All { get; } = [Missing, Partial, Complete];
}

public enum TimesheetDailyComplianceStatus
{
    Weekend,
    Future,
    Met,
    Partial,
    Missing
}

public sealed class TeamWeeklyDayColumn
{
    public DateTime Date { get; init; }
    public string DayLabel { get; init; } = string.Empty;
    public string DateLabel { get; init; } = string.Empty;
    public bool IsToday { get; init; }
    public bool IsFuture { get; init; }
}

public sealed class TeamWeeklyTaskRow
{
    public string Task { get; init; } = string.Empty;
    public string ProjectLabel { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public IReadOnlyList<decimal> DailyHours { get; init; } = [];
    public decimal WeeklyTotal => DailyHours.Sum();
}

public sealed class TeamWeeklyMemberRow
{
    public int UserId { get; init; }
    public string UserName { get; init; } = string.Empty;
    public string UserEmail { get; init; } = string.Empty;
    public string Designation { get; init; } = string.Empty;
    public string SubmissionStatus { get; init; } = TeamTimesheetSubmissionStatuses.Missing;
    public IReadOnlyList<decimal> DailyHours { get; init; } = [];
    public IReadOnlyList<TeamWeeklyTaskRow> Tasks { get; init; } = [];
    public decimal WeeklyTotal => DailyHours.Sum();
}

public sealed class TeamWeeklyTimesheetPageData
{
    public DateTime WeekStart { get; init; }
    public DateTime WeekEnd { get; init; }
    public bool IsCurrentWeek { get; init; }
    public int? MemberUserId { get; init; }
    public int? ProjectId { get; init; }
    public IReadOnlyList<TeamWeeklyDayColumn> Days { get; init; } = [];
    public IReadOnlyList<LookupItem> ProjectOptions { get; init; } = [];
    public IReadOnlyList<LookupItem> MemberOptions { get; init; } = [];
    public IReadOnlyList<TeamWeeklyMemberRow> Members { get; init; } = [];
    public decimal TeamWeeklyTotal => Members.Sum(m => m.WeeklyTotal);
}

public static class TimesheetDurationFormatter
{
    public static string Format(decimal hours)
    {
        if (hours <= 0)
        {
            return "—";
        }

        var totalMinutes = (int)Math.Round(hours * 60m, MidpointRounding.AwayFromZero);
        if (totalMinutes < 60)
        {
            return $"{totalMinutes}m";
        }

        var wholeHours = totalMinutes / 60;
        var minutes = totalMinutes % 60;
        return minutes == 0 ? $"{wholeHours}h" : $"{wholeHours}h {minutes:D2}m";
    }
}

public sealed class TimesheetReminderInfo
{
    public bool Show { get; init; }
    public string? ReminderType { get; init; }
    public string WorkDate { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}

public sealed class PagedUsersResult
{
    public int TotalCount { get; init; }
    public IReadOnlyList<UserListItem> Items { get; init; } = [];
}

/// <summary>Known role codes for seed/sample data only. Assigned roles come from <c>Roles</c> (<see cref="RoleListItem"/>).</summary>
public static class UserRoles
{
    public const string BusinessAdmin = "BusinessAdmin";
    public const string Admin = "Admin";
    public const string ProjectAdmin = "ProjectAdmin";
    public const string Contributor = "Contributor";
    public const string ReadOnly = "ReadOnly";

    /// <summary>Matches seeded default when no role applies; corresponds to role code in <c>Roles</c>.</summary>
    public const string DefaultRoleCode = ReadOnly;
}

public static class OrganizationStatuses
{
    public const string Pending = "Pending";
    public const string Active = "Active";
    public const string Rejected = "Rejected";
    public const string Suspended = "Suspended";
}

public sealed class OrgRegistrationInput
{
    [Required, StringLength(120)]
    [Display(Name = "Organization name")]
    public string Name { get; set; } = string.Empty;

    [StringLength(100)]
    [Display(Name = "Domain")]
    public string? Domain { get; set; }

    [Required, EmailAddress, StringLength(200)]
    [Display(Name = "Contact email")]
    public string ContactEmail { get; set; } = string.Empty;

    [Required, StringLength(80)]
    [Display(Name = "Admin first name")]
    public string AdminFirstName { get; set; } = string.Empty;

    [Required, StringLength(80)]
    [Display(Name = "Admin last name")]
    public string AdminLastName { get; set; } = string.Empty;

    [Required, StringLength(100, MinimumLength = 8)]
    [DataType(DataType.Password)]
    [Display(Name = "Password")]
    public string Password { get; set; } = string.Empty;

    [Required, DataType(DataType.Password)]
    [Compare(nameof(Password))]
    [Display(Name = "Confirm password")]
    public string ConfirmPassword { get; set; } = string.Empty;

    [Range(typeof(bool), "true", "true", ErrorMessage = "Please accept the terms to continue.")]
    [Display(Name = "I agree to the workspace terms")]
    public bool AcceptTerms { get; set; }

    [Range(1, int.MaxValue, ErrorMessage = "Select a subscription plan.")]
    [Display(Name = "Subscription plan")]
    public int PlanId { get; set; }
}

public sealed class OrganizationListItem
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Domain { get; init; }
    public string ContactEmail { get; init; } = string.Empty;
    public string Status { get; init; } = OrganizationStatuses.Pending;
    public DateTime CreatedUtc { get; init; }
    public DateTime? ApprovedUtc { get; init; }
    public string? PendingAdminName { get; init; }
    public string? PendingAdminEmail { get; init; }
    public int? PlanId { get; init; }
    public string? PlanName { get; init; }
    public string? PlanCode { get; init; }
}

public sealed class OrganizationDetail
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Domain { get; init; }
    public string ContactEmail { get; init; } = string.Empty;
    public string? LogoUrl { get; init; }
    public string Status { get; init; } = OrganizationStatuses.Pending;
    public string? RejectionNote { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime? ApprovedUtc { get; init; }
    public string? ApprovedByName { get; init; }
    public string? PendingAdminFirstName { get; init; }
    public string? PendingAdminLastName { get; init; }
    public string? PendingAdminEmail { get; init; }
    public int? PlanId { get; init; }
    public string? PlanName { get; init; }
    public string? PlanCode { get; init; }
    public int UserCount { get; init; }
    public int ProjectCount { get; init; }
    public IReadOnlyList<UserListItem> Users { get; init; } = [];
    public IReadOnlyList<ProjectSummary> Projects { get; init; } = [];
}

public sealed class UserLoginContext
{
    public int UserId { get; init; }
    public string Email { get; init; } = string.Empty;
    public string Role { get; init; } = UserRoles.DefaultRoleCode;
    public int? OrgId { get; init; }
    public string? OrgStatus { get; init; }
    public string? OrgName { get; init; }
}

/// <summary>Roles from <c>Roles</c> master for UI (onboarding).</summary>
public sealed record RoleListItem(string Code, string DisplayName);

public sealed class IssueEditInput : IValidatableObject
{
    [Required, StringLength(140)]
    public string Title { get; set; } = string.Empty;

    [Required, StringLength(240)]
    public string Summary { get; set; } = string.Empty;

    [Required]
    public string Description { get; set; } = string.Empty;

    /// <summary>Comma-separated mentioned user ids captured by the mentions editor.</summary>
    public string? MentionedUserIdsCsv { get; set; }

    [Required]
    [Display(Name = "Issue type")]
    public string IssueType { get; set; } = IssueTypeExtensions.Bug;

    [Required]
    public string Priority { get; set; } = IssuePriorityExtensions.Medium;

    [Required]
    public string Status { get; set; } = IssueStatusExtensions.Backlog;

    [Required, StringLength(80)]
    public string Assignee { get; set; } = string.Empty;

    [Required, StringLength(80)]
    public string Reporter { get; set; } = string.Empty;

    [Display(Name = "Story points")]
    [Range(0, 50)]
    public int? StoryPoints { get; set; }

    [Display(Name = "Start date")]
    [DataType(DataType.Date)]
    public DateTime? StartDate { get; set; }

    [Display(Name = "End date")]
    [DataType(DataType.Date)]
    public DateTime? EndDate { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (StartDate.HasValue && EndDate.HasValue && StartDate.Value.Date > EndDate.Value.Date)
        {
            yield return new ValidationResult(
                "End date must be on or after start date.",
                [nameof(StartDate), nameof(EndDate)]);
        }
    }
}

public sealed class CommentInput
{
    /// <summary>Set server-side from the signed-in user when posting; not bound from the form.</summary>
    [StringLength(80)]
    public string Author { get; set; } = string.Empty;

    [Required]
    public string Body { get; set; } = string.Empty;

    /// <summary>Comma-separated mentioned user ids captured by the mentions editor.</summary>
    public string? MentionedUserIdsCsv { get; set; }
}

public sealed class LookupItem
{
    public int Id { get; init; }
    public string Label { get; init; } = string.Empty;
    public DateTime? StartDate { get; init; }
    public DateTime? EndDate { get; init; }
}

public sealed class UserNotification
{
    public int Id { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Body { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public string? IssueKey { get; init; }
    public string? ProjectKey { get; init; }
    public bool IsRead { get; init; }
    public DateTime CreatedUtc { get; init; }
}

public sealed class PushSubscriptionRecord
{
    public int Id { get; init; }
    public int UserId { get; init; }
    public string Endpoint { get; init; } = string.Empty;
    public string P256dh { get; init; } = string.Empty;
    public string Auth { get; init; } = string.Empty;
}

public static class IssueStatusExtensions
{
    public const string Backlog = "Backlog";
    public const string InProgress = "InProgress";
    public const string InReview = "InReview";
    public const string Done = "Done";

    public static readonly IReadOnlyList<string> AllTokens = [Backlog, InProgress, InReview, Done];

    public static string ToLabel(string token) => token switch
    {
        InProgress => "In progress",
        InReview => "In review",
        _ => token
    };
}

public static class IssuePriorityExtensions
{
    public const string Low = "Low";
    public const string Medium = "Medium";
    public const string High = "High";

    public static readonly IReadOnlyList<string> AllTokens = [Low, Medium, High];

    public static string ToLabel(string token) => token;

    public static string ToCssToken(string token) => token.ToLowerInvariant();
}

public static class IssueTypeExtensions
{
    public const string Story = "Story";
    public const string Task = "Task";
    public const string Bug = "Bug";
    public const string Epic = "Epic";

    /// <summary>Epics first, then work that typically rolls up to them.</summary>
    public static readonly IReadOnlyList<string> AllTokens = [Epic, Story, Task, Bug];
}

public static class DeliveryModelExtensions
{
    public const string Waterfall = "Waterfall";
    public const string Scrum = "Scrum";
    public const string Kanban = "Kanban";
    public const string Hybrid = "Hybrid";
    public const string Agile = "Agile";

    public static readonly IReadOnlyList<string> AllTokens = [Waterfall, Scrum, Kanban, Hybrid, Agile];

    public const int KanbanWipWarningThreshold = 5;

    public static string ToLabel(string token) => token;

    public static IReadOnlyList<string> GetGuidance(string token) => token switch
    {
        Waterfall =>
        [
            "Prefer forward-only progress from backlog to done.",
            "Set start and end dates for non-epic items.",
            "Use phase gate checklist in the description."
        ],
        Scrum =>
        [
            "Break work into sprint-sized stories and tasks.",
            "Prefer smaller story points per item.",
            "Check definition of done before moving to done."
        ],
        Kanban =>
        [
            "Keep work in progress limited per assignee.",
            "Prefer small items for steady flow.",
            "Move work continuously across the board."
        ],
        Hybrid =>
        [
            "Blend sprint planning with continuous delivery flow.",
            "Use dates for milestones and track throughput."
        ],
        _ =>
        [
            "Deliver iteratively with frequent reviews.",
            "Prefer small, testable work increments."
        ]
    };

    public static IReadOnlyList<string> GetStandardStatusPath(string token) => token switch
    {
        Waterfall or Scrum or Kanban or Hybrid or Agile => [IssueStatusExtensions.Backlog, IssueStatusExtensions.InProgress, IssueStatusExtensions.InReview, IssueStatusExtensions.Done],
        _ => [IssueStatusExtensions.Backlog, IssueStatusExtensions.InProgress, IssueStatusExtensions.InReview, IssueStatusExtensions.Done]
    };

    public static string GetStatusPathLabel(string token) =>
        string.Join(" -> ", GetStandardStatusPath(token).Select(IssueStatusExtensions.ToLabel));

    public static int GetStatusRank(string status) => status switch
    {
        IssueStatusExtensions.Backlog => 0,
        IssueStatusExtensions.InProgress => 1,
        IssueStatusExtensions.InReview => 2,
        IssueStatusExtensions.Done => 3,
        _ => 0
    };
}

public sealed class AuditEventSummary
{
    public long Id { get; init; }
    public string ActionType { get; init; } = string.Empty;
    public string? ActorName { get; init; }
    public string Description { get; init; } = string.Empty;
    public string? FieldName { get; init; }
    public string? OldValue { get; init; }
    public string? NewValue { get; init; }
    public DateTime CreatedUtc { get; init; }
}

public sealed class SprintSummary
{
    public int Id { get; init; }
    public int ProjectId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Goal { get; init; } = string.Empty;
    public DateTime StartDate { get; init; }
    public DateTime EndDate { get; init; }
    public string Status { get; init; } = SprintStatusExtensions.Planned;
    public int IssueCount { get; init; }
    public int TotalStoryPoints { get; init; }
}

public static class SprintStatusExtensions
{
    public const string Planned = "Planned";
    public const string Active = "Active";
    public const string Closed = "Closed";
    public static IReadOnlyList<string> AllTokens { get; } = [Planned, Active, Closed];
}

public sealed class SprintCreateInput
{
    public int ProjectId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Goal { get; set; } = string.Empty;
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
}

public sealed class BurndownPoint
{
    public DateTime Date { get; init; }
    public int RemainingPoints { get; init; }
    public int RemainingIssues { get; init; }
}

public sealed class VelocityPoint
{
    public string SprintName { get; init; } = string.Empty;
    public int CompletedPoints { get; init; }
}

public sealed class IssueLinkRef
{
    public int Id { get; init; }
    public int SourceIssueId { get; init; }
    public int TargetIssueId { get; init; }
    public string LinkType { get; init; } = string.Empty;
    public string TargetIssueKey { get; init; } = string.Empty;
    public string TargetTitle { get; init; } = string.Empty;
}

public static class IssueLinkTypes
{
    public const string Blocks = "Blocks";
    public const string IsBlockedBy = "IsBlockedBy";
    public const string RelatesTo = "RelatesTo";
    public const string Duplicates = "Duplicates";
    public static IReadOnlyList<string> AllTokens { get; } = [Blocks, IsBlockedBy, RelatesTo, Duplicates];
}

public sealed class LabelItem
{
    public int Id { get; init; }
    public int ProjectId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Color { get; init; } = "#6B778C";
}

public sealed class ComponentItem
{
    public int Id { get; init; }
    public int ProjectId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
}

public sealed class VersionItem
{
    public int Id { get; init; }
    public int ProjectId { get; init; }
    public string Name { get; init; } = string.Empty;
    public DateTime? ReleaseDate { get; init; }
    public bool IsReleased { get; init; }
}

public sealed class SavedFilter
{
    public int Id { get; init; }
    public int UserId { get; init; }
    public int? ProjectId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string FilterJson { get; init; } = string.Empty;
}

public sealed class GlobalSearchResult
{
    public int Id { get; init; }
    public string IssueKey { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string ProjectKey { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string IssueType { get; init; } = string.Empty;
    public string Assignee { get; init; } = string.Empty;
}

public sealed class PagedGlobalSearchResult
{
    public int TotalCount { get; init; }
    public IReadOnlyList<GlobalSearchResult> Items { get; init; } = [];
}

public sealed class BulkUpdateInput
{
    public IReadOnlyList<int> IssueIds { get; init; } = [];
    public string? Status { get; init; }
    public string? Assignee { get; init; }
    public int? SprintId { get; init; }
    public int? LabelId { get; init; }
}

public sealed class ProjectIntegration
{
    public int Id { get; init; }
    public int ProjectId { get; init; }
    public string Provider { get; init; } = string.Empty;
    public string RepoFullName { get; init; } = string.Empty;
    public string? WebhookSecret { get; init; }
    public bool IsConnected { get; init; }
}

public sealed class IssueExternalLink
{
    public int Id { get; init; }
    public int IssueId { get; init; }
    public string Provider { get; init; } = string.Empty;
    public string ExternalType { get; init; } = string.Empty;
    public string ExternalUrl { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
}

public sealed class IssueBuildStatus
{
    public int Id { get; init; }
    public int IssueId { get; init; }
    public string Pipeline { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public DateTime UpdatedUtc { get; init; }
}

public sealed class WebhookSubscription
{
    public int Id { get; init; }
    public int? ProjectId { get; init; }
    public string EventType { get; init; } = string.Empty;
    public string TargetUrl { get; init; } = string.Empty;
    public string Secret { get; init; } = string.Empty;
    public bool IsActive { get; init; }
}

public sealed class ApiKeyRecord
{
    public int Id { get; init; }
    public int UserId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string KeyHash { get; init; } = string.Empty;
    public DateTime CreatedUtc { get; init; }
}

public sealed class IssueEditLockInfo
{
    public int IssueId { get; init; }
    public string FieldName { get; init; } = string.Empty;
    public int UserId { get; init; }
    public string UserDisplayName { get; init; } = string.Empty;
    public DateTime ExpiresUtc { get; init; }
}

public sealed class AutomationRule
{
    public int Id { get; init; }
    public int ProjectId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string TriggerType { get; init; } = string.Empty;
    public string ConditionsJson { get; init; } = "{}";
    public string ActionsJson { get; init; } = "{}";
    public bool IsActive { get; init; }
}

public sealed class PasswordResetToken
{
    public int Id { get; init; }
    public int UserId { get; init; }
    public string TokenHash { get; init; } = string.Empty;
    public DateTime ExpiresUtc { get; init; }
}
