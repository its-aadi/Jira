using WorkOps.Models;

namespace WorkOps.Services;

public partial interface IWorkOpsRepository
{
    Task InitializeAsync();
    Task<WorkspaceDashboard> GetWorkspaceDashboardAsync(string? search, string? status, bool includeUserAggregates = false);
    Task<IReadOnlyList<ProjectSummary>> GetProjectsListAsync();
    Task<ProjectBoard?> GetProjectBoardAsync(int projectId, int? filterAssigneeUserId = null);
    Task<int> CreateProjectAsync(ProjectCreateInput input);
    Task<ProjectForEdit?> GetProjectForEditAsync(int projectId);
    Task UpdateProjectAsync(int projectId, ProjectUpdateInput input);
    Task<IReadOnlyList<IssueSummary>> GetProjectWorkItemsAsync(int projectId, ProjectWorkItemFilter filter);
    Task<ProjectWorkflowConfig> GetProjectWorkflowAsync(int projectId);
    Task SaveProjectWorkflowAsync(int projectId, ProjectWorkflowConfig config);
    Task CreateUserAsync(UserCreateInput input);
    Task<int> CreateUserWithProjectRightsAsync(UserOnboardingInput input);
    Task<bool> ValidateUserCredentialsAsync(string email, string password);

    Task ChangeUserPasswordAsync(int userId, string currentPassword, string newPassword);

    Task<DailyTimesheetView> GetMyTimesheetAsync(int userId, DateTime workDate);
    Task SaveMyTimesheetAsync(int userId, DateTime workDate, IReadOnlyList<TimesheetLineInput> lines);
    Task<IReadOnlyList<LookupItem>> GetAllActiveProjectsForTimesheetAsync();
    Task<bool> HasTimesheetHoursForDateAsync(int userId, DateTime workDate);
    Task<TimesheetReminderInfo> GetTimesheetReminderAsync(int userId, int reminderHourLocal);
    Task<TeamTimesheetPageData> GetTeamTimesheetsAsync(int actorUserId, DateTime workDate, int? projectId);
    Task<TeamWeeklyTimesheetPageData> GetTeamWeeklyTimesheetsAsync(
        int actorUserId,
        DateTime weekStart,
        int? memberUserId,
        int? projectId);
    Task<IReadOnlyList<TimesheetExportRow>> GetTimesheetExportRowsAsync(
        int actorUserId,
        DateTime dateFrom,
        DateTime dateTo,
        int? memberUserId,
        int? projectId);

    /// <summary>Returns the user id for a matching email, or null if not found.</summary>
    Task<int?> GetUserIdByEmailAsync(string email);
    Task<string?> GetUserRoleByEmailAsync(string email);

    /// <summary>All rows from <c>Roles</c> for assignment UI (sorted by display name).</summary>
    Task<IReadOnlyList<RoleListItem>> GetSystemRolesAsync();

    /// <summary>Permission codes for the role from <c>RolePermissions</c> (JWT <c>perm</c> claims).</summary>
    Task<IReadOnlyList<string>> GetPermissionsForRoleAsync(string roleCode);
    Task<string?> GetUserEmailByIdAsync(int userId);
    Task<PagedUsersResult> GetUsersPageAsync(int pageNumber, int pageSize);

    Task<UserForAdminEdit?> GetUserForAdminEditAsync(int userId);

    /// <summary>Loads the signed-in user's identity (name, designation, email) without org-admin filters.</summary>
    Task<UserForAdminEdit?> GetUserProfileByIdAsync(int userId);

    Task UpdateUserAdminAsync(int userId, UserAdminEditInput input);

    Task<ProjectAccessPageData> GetProjectAccessPageDataAsync(int projectId);

    Task<IReadOnlyList<int>> GetProjectTeamUserIdsAsync(int projectId);

    /// <summary>Assignable members only (excludes project lead and admins).</summary>
    Task<IReadOnlyList<int>> GetProjectAssignableTeamUserIdsAsync(int projectId);

    Task UpdateProjectTeamAccessAsync(int projectId, IReadOnlyList<int> userIds);

    /// <summary>Display name as stored (FirstName + space + LastName), or null if not found / inactive.</summary>
    Task<string?> GetUserDisplayNameByEmailAsync(string email);

    /// <summary>Active users whose display name or email contains the query (case-insensitive), ordered by name.</summary>
    Task<IReadOnlyList<string>> SearchUserDisplayNamesAsync(string? query, int take);

    /// <summary>Assignable project members whose display name matches the query (for assignee autocomplete).</summary>
    Task<IReadOnlyList<string>> SearchProjectAssignableUserDisplayNamesAsync(int projectId, string? query, int take);
    Task<IReadOnlyList<LookupItem>> SearchUsersForMentionsAsync(string? query, int take);

    Task<Guid> CreateUserSessionAsync(int userId, string refreshTokenHash, string? userAgent, string? ip);
    Task<UserSessionRow?> GetUserSessionAsync(Guid id);
    Task UpdateSessionLastActivityOnlyAsync(Guid id, DateTime lastActivityUtc);
    Task UpdateSessionRefreshAndActivityAsync(Guid id, string newRefreshTokenHash, DateTime lastActivityUtc);
    Task RevokeUserSessionAsync(Guid id);

    Task<IssueDetails?> GetIssueAsync(int issueId);
    Task<IReadOnlyList<LookupItem>> GetProjectLookupAsync();
    Task<string?> GetProjectDeliveryModelAsync(int projectId);
    Task<int> GetInProgressIssueCountForAssigneeAsync(int projectId, string assigneeDisplayName, int? excludeIssueId = null);
    Task<int> CreateIssueAsync(IssueCreateInput input);
    Task UpdateIssueStatusAsync(int issueId, string status);
    Task UpdateIssueAsync(int issueId, IssueEditInput input);
    Task AddCommentAsync(int issueId, CommentInput input);
    Task<int> AddIssueAttachmentAsync(int issueId, string fileName, string contentType, byte[] content);
    Task<IssueAttachmentDownload?> GetIssueAttachmentAsync(int attachmentId);
    Task<int> GetUnreadNotificationCountAsync(int userId);
    Task<IReadOnlyList<UserNotification>> GetNotificationsAsync(int userId, int take);
    Task MarkAllNotificationsReadAsync(int userId);
    Task MarkNotificationReadAsync(int userId, int notificationId);
    Task UpsertPushSubscriptionAsync(int userId, string endpoint, string p256dh, string auth);
    Task RemovePushSubscriptionAsync(int userId, string endpoint);
    Task<IReadOnlyList<PushSubscriptionRecord>> GetPushSubscriptionsAsync(int userId);

    /// <summary>Epics or user stories in a project, for parent linking when creating an issue.</summary>
    Task<IReadOnlyList<LookupItem>> GetIssuesForParentLinkAsync(int projectId, string requiredParentIssueType);

    /// <summary>Null if the parent id is valid for the new type and project; otherwise an error message for ModelState.</summary>
    Task<string?> GetParentLinkValidationErrorAsync(int projectId, int? parentIssueId, string newIssueType, DateTime? childStartDate, DateTime? childEndDate);
}
