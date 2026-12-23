using System.Data;
using System.Security.Claims;
using System.Text.Json;
using WorkOps.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;

namespace WorkOps.Services;

public sealed partial class SqlWorkOpsRepository : IWorkOpsRepository
{
    private const string MentionSourceIssueDescription = "IssueDescription";
    private const string MentionSourceComment = "Comment";
    private static readonly JsonSerializerOptions WorkflowJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _connectionString;
    private readonly ILogger<SqlWorkOpsRepository> _logger;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimesheetComplianceService _timesheetCompliance;

    public SqlWorkOpsRepository(
        IConfiguration configuration,
        ILogger<SqlWorkOpsRepository> logger,
        IHttpContextAccessor httpContextAccessor,
        IServiceScopeFactory scopeFactory,
        TimesheetComplianceService timesheetCompliance)
    {
        _connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("DefaultConnection is missing.");
        _logger = logger;
        _httpContextAccessor = httpContextAccessor;
        _scopeFactory = scopeFactory;
        _timesheetCompliance = timesheetCompliance;
    }

    private async Task DispatchNotificationAsync(NotificationPayload payload)
    {
        using var scope = _scopeFactory.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<INotificationDispatcher>();
        await dispatcher.DispatchAsync(payload);
    }

    private int? GetActorUserId()
    {
        var user = _httpContextAccessor.HttpContext?.User;
        if (user is null || user.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        var s = user.FindFirstValue(ClaimTypes.NameIdentifier);
        return int.TryParse(s, out var id) && id > 0 ? id : null;
    }

    private static async Task<bool> UserExistsAsync(SqlConnection connection, SqlTransaction? transaction, int userId)
    {
        const string sql = "SELECT 1 FROM Users WHERE Id = @Id;";
        await using var command = transaction is null
            ? new SqlCommand(sql, connection)
            : new SqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("@Id", userId);
        return await command.ExecuteScalarAsync() is not null;
    }

    /// <summary>JWT actor when present in <c>Users</c>; otherwise <paramref name="fallbackUserId"/>.</summary>
    private async Task<int> ResolveActorUserIdAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        int fallbackUserId)
    {
        var actor = GetActorUserId();
        if (actor is int id && await UserExistsAsync(connection, transaction, id))
        {
            return id;
        }

        return fallbackUserId;
    }

    private string? GetAuthenticatedEmail() =>
        _httpContextAccessor.HttpContext?.User.FindFirstValue(ClaimTypes.Email);

    private static async Task<int?> TryGetUserIdByEmailAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        string email)
    {
        const string sql = "SELECT Id FROM Users WHERE LOWER(Email) = LOWER(@Email) AND IsActive = 1;";
        await using var command = transaction is null
            ? new SqlCommand(sql, connection)
            : new SqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("@Email", email.Trim());
        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? null : Convert.ToInt32(result);
    }

    private async Task<int?> ResolveAuthenticatedUserIdAsync(SqlConnection connection, SqlTransaction? transaction)
    {
        var email = GetAuthenticatedEmail();
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        return await TryGetUserIdByEmailAsync(connection, transaction, email);
    }

    private async Task<int?> ResolveOptionalActorUserIdAsync(SqlConnection connection, SqlTransaction? transaction)
    {
        var actor = GetActorUserId();
        if (actor is int id && await UserExistsAsync(connection, transaction, id))
        {
            return id;
        }

        return await ResolveAuthenticatedUserIdAsync(connection, transaction);
    }

    /// <summary>Returns canonical <c>Roles.[Code]</c> or null if unknown.</summary>
    private static async Task<string?> ResolveRoleFromDatabaseAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        string? roleCandidate,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(roleCandidate))
        {
            return null;
        }

        const string sql = """
            SELECT TOP (1) [Code]
            FROM Roles
            WHERE LOWER(RTRIM(LTRIM([Code]))) = LOWER(RTRIM(LTRIM(@Code)));
            """;
        await using var cmd = new SqlCommand(sql, connection);
        if (transaction is not null)
        {
            cmd.Transaction = transaction;
        }

        cmd.Parameters.AddWithValue("@Code", roleCandidate.Trim());
        var result = await cmd.ExecuteScalarAsync(cancellationToken);
        return result as string;
    }

    private async Task ApplyAuditSessionContextAsync(SqlConnection connection)
    {
        await EnsureAuditEventsMergedColumnsAsync(connection);

        var http = _httpContextAccessor.HttpContext;
        var actorUserId = GetActorUserId();
        Guid? correlationId = null;
        if (http is not null && Guid.TryParse(http.TraceIdentifier, out var parsed))
        {
            correlationId = parsed;
        }

        var ipAddress = http?.Connection.RemoteIpAddress?.ToString();
        var userAgent = http?.Request.Headers.UserAgent.ToString();

        const string sql = "EXEC sp_set_session_context @key=@Key, @value=@Value, @read_only=0;";
        async Task SetAsync(string key, object? value)
        {
            await using var cmd = new SqlCommand(sql, connection);
            cmd.Parameters.AddWithValue("@Key", key);
            cmd.Parameters.AddWithValue("@Value", value ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync();
        }

        await SetAsync("ActorUserId", actorUserId);
        await SetAsync("CorrelationId", correlationId);
        await SetAsync("IpAddress", ipAddress);
        await SetAsync("UserAgent", userAgent);
    }

    private static async Task EnsureAuditEventsMergedColumnsAsync(SqlConnection connection)
    {
        const string sql = """
            IF OBJECT_ID(N'dbo.AuditEvents', N'U') IS NOT NULL
            BEGIN
                IF COL_LENGTH('dbo.AuditEvents', 'FieldName') IS NULL
                    ALTER TABLE dbo.AuditEvents ADD FieldName NVARCHAR(128) NULL;
                IF COL_LENGTH('dbo.AuditEvents', 'OldValue') IS NULL
                    ALTER TABLE dbo.AuditEvents ADD OldValue NVARCHAR(MAX) NULL;
                IF COL_LENGTH('dbo.AuditEvents', 'NewValue') IS NULL
                    ALTER TABLE dbo.AuditEvents ADD NewValue NVARCHAR(MAX) NULL;
            END;
            """;

        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public async Task InitializeAsync()
    {
        await CreateDatabaseIfNeededAsync();
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await EnsureSchemaAsync(connection);
        await EnsureExtendedSchemaAsync(connection);
        await EnsureOrganizationsSchemaAsync(connection);
        await SeedAsync(connection);
    }

    public async Task<WorkspaceDashboard> GetWorkspaceDashboardAsync(string? search, string? status, bool includeUserAggregates = false)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        var actorUserId = GetActorUserId();
        var projects = await GetProjectSummariesAsync(connection);
        var issues = await GetIssueSummariesAsync(connection, search, status, null, actorUserId: actorUserId);

        foreach (var issue in issues)
        {
            if (!projects.TryGetValue(issue.ProjectKey, out var project))
            {
                continue;
            }

            if (issue.Status == IssueStatusExtensions.Done)
            {
                project.DoneIssueCount++;
            }
            else
            {
                project.OpenIssueCount++;
            }
        }

        var projectList = projects.Values.OrderBy(x => x.Name).ToList();
        var openIssues = issues.Count(i => i.Status != IssueStatusExtensions.Done);
        var doneIssues = issues.Count - openIssues;

        var myIssues = actorUserId is int uid
            ? issues.Where(i => i.AssigneeUserId == uid).ToList()
            : [];
        var myOpenIssues = myIssues.Where(i => i.Status != IssueStatusExtensions.Done).ToList();
        var myDoneIssues = myIssues.Count - myOpenIssues.Count;
        var today = DateTime.UtcNow.Date;
        var dueSoonCutoff = today.AddDays(7);

        int activeUsers = 0;
        int inactiveUsers = 0;
        List<NamedCount> usersByRole = [];
        if (includeUserAggregates)
        {
            (activeUsers, inactiveUsers, usersByRole) = await GetUserAggregatesAsync(connection);
        }

        var kpis = new WorkspaceDashboardKpis
        {
            ProjectCount = projectList.Count,
            TotalIssues = issues.Count,
            OpenIssues = openIssues,
            DoneIssues = doneIssues,
            StatusCounts = CountIssuesByStatus(issues),
            PriorityCounts = CountIssuesByPriority(issues),
            IssueTypeCounts = CountIssuesByType(issues),
            ProjectShareCounts = CountByProjectKey(issues),
            AssigneeOpenCounts = CountOpenByAssignee(issues),
            ActivityByWeek = CountActivityByWeek(issues),
            ProjectBreakdowns = projectList
                .Where(p => p.OpenIssueCount > 0 || p.DoneIssueCount > 0)
                .OrderByDescending(p => p.OpenIssueCount + p.DoneIssueCount)
                .Take(10)
                .Select(p => new ProjectIssueBreakdown
                {
                    ProjectKey = p.Key,
                    ProjectName = p.Name,
                    OpenCount = p.OpenIssueCount,
                    DoneCount = p.DoneIssueCount
                })
                .ToList(),
            AssignedToMeOpen = myOpenIssues.Count,
            AssignedToMeDone = myDoneIssues,
            DueSoonCount = myOpenIssues.Count(i =>
                i.EndDate is DateTime end &&
                end.Date >= today &&
                end.Date <= dueSoonCutoff),
            OverdueCount = myOpenIssues.Count(i =>
                i.EndDate is DateTime end &&
                end.Date < today),
            MyStatusCounts = CountIssuesByStatus(myIssues),
            MyPriorityCounts = CountIssuesByPriority(myIssues),
            MyIssueTypeCounts = CountIssuesByType(myIssues),
            MyProjectCounts = CountByProjectKey(myIssues),
            MyDueBreakdown = CountMyDueBreakdown(myOpenIssues, today, dueSoonCutoff),
            MyActivityByWeek = CountActivityByWeek(myIssues),
            RecentMyIssues = myIssues
                .OrderByDescending(i => i.UpdatedUtc)
                .Take(5)
                .ToList(),
            ActiveUserCount = activeUsers,
            InactiveUserCount = inactiveUsers,
            UsersByRole = usersByRole
        };

        if (IsActorBusinessAdmin() && GetActorOrgId() is null)
        {
            var platform = await GetBusinessAdminPlatformKpisAsync(connection);
            kpis = new WorkspaceDashboardKpis
            {
                ProjectCount = platform.PlatformProjectCount,
                TotalIssues = issues.Count,
                OpenIssues = openIssues,
                DoneIssues = doneIssues,
                StatusCounts = kpis.StatusCounts,
                PriorityCounts = kpis.PriorityCounts,
                IssueTypeCounts = kpis.IssueTypeCounts,
                ProjectShareCounts = kpis.ProjectShareCounts,
                AssigneeOpenCounts = kpis.AssigneeOpenCounts,
                ActivityByWeek = kpis.ActivityByWeek,
                ProjectBreakdowns = kpis.ProjectBreakdowns,
                AssignedToMeOpen = kpis.AssignedToMeOpen,
                AssignedToMeDone = kpis.AssignedToMeDone,
                DueSoonCount = kpis.DueSoonCount,
                OverdueCount = kpis.OverdueCount,
                MyStatusCounts = kpis.MyStatusCounts,
                MyPriorityCounts = kpis.MyPriorityCounts,
                MyIssueTypeCounts = kpis.MyIssueTypeCounts,
                MyProjectCounts = kpis.MyProjectCounts,
                MyDueBreakdown = kpis.MyDueBreakdown,
                MyActivityByWeek = kpis.MyActivityByWeek,
                RecentMyIssues = kpis.RecentMyIssues,
                ActiveUserCount = platform.PlatformUserCount,
                InactiveUserCount = 0,
                UsersByRole = kpis.UsersByRole,
                PendingOrgCount = platform.PendingOrgCount,
                ActiveOrgCount = platform.ActiveOrgCount,
                SuspendedOrgCount = platform.SuspendedOrgCount,
                RejectedOrgCount = platform.RejectedOrgCount,
                TotalOrgCount = platform.TotalOrgCount,
                PlatformUserCount = platform.PlatformUserCount,
                PlatformProjectCount = platform.PlatformProjectCount,
                NewOrgsLast30Days = platform.NewOrgsLast30Days,
                NewOrgsLast7Days = platform.NewOrgsLast7Days,
                AgingPendingOrgCount = platform.AgingPendingOrgCount,
                OrgsWithCustomFeatures = platform.OrgsWithCustomFeatures,
                OrgsByStatus = platform.OrgsByStatus,
                FeatureAdoption = platform.FeatureAdoption,
                NewOrgsByWeek = platform.NewOrgsByWeek
            };
        }

        return new WorkspaceDashboard
        {
            TotalIssues = issues.Count,
            Projects = projectList,
            Kpis = kpis
        };
    }

    private async Task<(
        int PendingOrgCount,
        int ActiveOrgCount,
        int SuspendedOrgCount,
        int RejectedOrgCount,
        int TotalOrgCount,
        int PlatformUserCount,
        int PlatformProjectCount,
        int NewOrgsLast30Days,
        int NewOrgsLast7Days,
        int AgingPendingOrgCount,
        int OrgsWithCustomFeatures,
        IReadOnlyList<NamedCount> OrgsByStatus,
        IReadOnlyList<NamedCount> FeatureAdoption,
        IReadOnlyList<NamedCount> NewOrgsByWeek)> GetBusinessAdminPlatformKpisAsync(SqlConnection connection)
    {
        const string orgSql = """
            SELECT
                SUM(CASE WHEN Status = N'Pending' THEN 1 ELSE 0 END),
                SUM(CASE WHEN Status = N'Active' THEN 1 ELSE 0 END),
                SUM(CASE WHEN Status = N'Suspended' THEN 1 ELSE 0 END),
                SUM(CASE WHEN Status = N'Rejected' THEN 1 ELSE 0 END),
                COUNT(*),
                SUM(CASE WHEN CreatedUtc >= DATEADD(day, -30, SYSUTCDATETIME()) THEN 1 ELSE 0 END),
                SUM(CASE WHEN CreatedUtc >= DATEADD(day, -7, SYSUTCDATETIME()) THEN 1 ELSE 0 END),
                SUM(CASE WHEN Status = N'Pending' AND CreatedUtc < DATEADD(day, -7, SYSUTCDATETIME()) THEN 1 ELSE 0 END)
            FROM Organizations;
            """;

        int pending = 0, active = 0, suspended = 0, rejected = 0, total = 0, new30 = 0, new7 = 0, agingPending = 0;
        await using (var cmd = new SqlCommand(orgSql, connection))
        {
            await using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                pending = reader.IsDBNull(0) ? 0 : Convert.ToInt32(reader.GetValue(0));
                active = reader.IsDBNull(1) ? 0 : Convert.ToInt32(reader.GetValue(1));
                suspended = reader.IsDBNull(2) ? 0 : Convert.ToInt32(reader.GetValue(2));
                rejected = reader.IsDBNull(3) ? 0 : Convert.ToInt32(reader.GetValue(3));
                total = reader.IsDBNull(4) ? 0 : Convert.ToInt32(reader.GetValue(4));
                new30 = reader.IsDBNull(5) ? 0 : Convert.ToInt32(reader.GetValue(5));
                new7 = reader.IsDBNull(6) ? 0 : Convert.ToInt32(reader.GetValue(6));
                agingPending = reader.IsDBNull(7) ? 0 : Convert.ToInt32(reader.GetValue(7));
            }
        }

        var orgsByStatus = new List<NamedCount>
        {
            new() { Name = "Pending", Count = pending },
            new() { Name = "Active", Count = active },
            new() { Name = "Suspended", Count = suspended },
            new() { Name = "Rejected", Count = rejected }
        }.Where(x => x.Count > 0).ToList();

        // Keep the doughnut informative even when only one status exists.
        if (orgsByStatus.Count == 0 && total > 0)
        {
            orgsByStatus.Add(new NamedCount { Name = "Active", Count = total });
        }

        var featureAdoption = new List<NamedCount>();
        var orgsWithCustomFeatures = 0;
        if (await TableExistsAsync(connection, "OrgFeatureEntitlements"))
        {
            const string featureSql = """
                SELECT f.Name, COUNT(*)
                FROM OrgFeatureEntitlements e
                INNER JOIN AppFeatures f ON f.Code = e.FeatureCode
                WHERE e.IsEnabled = 1 AND f.IsActive = 1
                GROUP BY f.Name
                ORDER BY COUNT(*) DESC, f.Name;
                """;
            await using (var cmd = new SqlCommand(featureSql, connection))
            await using (var reader = await cmd.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    featureAdoption.Add(new NamedCount
                    {
                        Name = reader.GetString(0),
                        Count = reader.GetInt32(1)
                    });
                }
            }

            await using (var cmd = new SqlCommand(
                             "SELECT COUNT(DISTINCT OrganizationId) FROM OrgFeatureEntitlements;",
                             connection))
            {
                orgsWithCustomFeatures = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            }
        }

        var newOrgsByWeek = await CountNewOrgsByWeekAsync(connection, 8);

        return (pending, active, suspended, rejected, total, 0, 0, new30, new7, agingPending,
            orgsWithCustomFeatures, orgsByStatus, featureAdoption, newOrgsByWeek);
    }

    private static async Task<IReadOnlyList<NamedCount>> CountNewOrgsByWeekAsync(SqlConnection connection, int weeks)
    {
        var today = DateTime.UtcNow.Date;
        var start = today.AddDays(-7 * (weeks - 1));
        var created = new List<DateTime>();
        const string sql = """
            SELECT CreatedUtc
            FROM Organizations
            WHERE CreatedUtc >= @Start;
            """;
        await using (var cmd = new SqlCommand(sql, connection))
        {
            cmd.Parameters.AddWithValue("@Start", start);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                created.Add(reader.GetDateTime(0).Date);
            }
        }

        var result = new List<NamedCount>();
        for (var w = weeks - 1; w >= 0; w--)
        {
            var weekStart = today.AddDays(-7 * w);
            var weekEnd = weekStart.AddDays(7);
            result.Add(new NamedCount
            {
                Name = weekStart.ToString("MMM d"),
                Count = created.Count(d => d >= weekStart && d < weekEnd)
            });
        }

        return result;
    }

    private static async Task<bool> TableExistsAsync(SqlConnection connection, string tableName)
    {
        const string sql = "SELECT OBJECT_ID(@Name, N'U');";
        await using var cmd = new SqlCommand(sql, connection);
        cmd.Parameters.AddWithValue("@Name", "dbo." + tableName);
        var result = await cmd.ExecuteScalarAsync();
        return result is not null and not DBNull;
    }

    private static IReadOnlyList<NamedCount> CountIssuesByStatus(IEnumerable<IssueSummary> issues)
    {
        return IssueStatusExtensions.AllTokens
            .Select(token => new NamedCount
            {
                Name = IssueStatusExtensions.ToLabel(token),
                Count = issues.Count(i => i.Status == token)
            })
            .Where(x => x.Count > 0)
            .ToList();
    }

    private static IReadOnlyList<NamedCount> CountIssuesByPriority(IEnumerable<IssueSummary> issues)
    {
        return IssuePriorityExtensions.AllTokens
            .Select(token => new NamedCount
            {
                Name = IssuePriorityExtensions.ToLabel(token),
                Count = issues.Count(i => i.Priority == token)
            })
            .Where(x => x.Count > 0)
            .ToList();
    }

    private static IReadOnlyList<NamedCount> CountIssuesByType(IEnumerable<IssueSummary> issues)
    {
        return IssueTypeExtensions.AllTokens
            .Select(token => new NamedCount
            {
                Name = token,
                Count = issues.Count(i => i.IssueType == token)
            })
            .Where(x => x.Count > 0)
            .ToList();
    }

    private static IReadOnlyList<NamedCount> CountByProjectKey(IEnumerable<IssueSummary> issues, int take = 8)
    {
        return issues
            .GroupBy(i => i.ProjectKey)
            .Select(g => new NamedCount { Name = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count)
            .Take(take)
            .ToList();
    }

    private static IReadOnlyList<NamedCount> CountOpenByAssignee(IEnumerable<IssueSummary> issues, int take = 8)
    {
        return issues
            .Where(i => i.Status != IssueStatusExtensions.Done)
            .GroupBy(i => i.Assignee)
            .Select(g => new NamedCount { Name = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count)
            .Take(take)
            .ToList();
    }

    private static IReadOnlyList<NamedCount> CountActivityByWeek(IEnumerable<IssueSummary> issues, int weeks = 6)
    {
        var today = DateTime.UtcNow.Date;
        var result = new List<NamedCount>();
        for (var w = weeks - 1; w >= 0; w--)
        {
            var weekStart = today.AddDays(-7 * w);
            var weekEnd = weekStart.AddDays(7);
            var count = issues.Count(i =>
            {
                var updated = i.UpdatedUtc.Date;
                return updated >= weekStart && updated < weekEnd;
            });
            result.Add(new NamedCount
            {
                Name = weekStart.ToString("MMM d"),
                Count = count
            });
        }

        return result;
    }

    private static IReadOnlyList<NamedCount> CountMyDueBreakdown(
        IEnumerable<IssueSummary> myOpenIssues,
        DateTime today,
        DateTime dueSoonCutoff)
    {
        var list = myOpenIssues.ToList();
        return new[]
        {
            new NamedCount
            {
                Name = "Due soon",
                Count = list.Count(i => i.EndDate is DateTime end && end.Date >= today && end.Date <= dueSoonCutoff)
            },
            new NamedCount
            {
                Name = "Overdue",
                Count = list.Count(i => i.EndDate is DateTime end && end.Date < today)
            },
            new NamedCount
            {
                Name = "On track",
                Count = list.Count(i => i.EndDate is DateTime end && end.Date > dueSoonCutoff)
            },
            new NamedCount
            {
                Name = "No due date",
                Count = list.Count(i => !i.EndDate.HasValue)
            }
        }.Where(x => x.Count > 0).ToList();
    }

    private static async Task<(int Active, int Inactive, List<NamedCount> ByRole)> GetUserAggregatesAsync(SqlConnection connection)
    {
        const string countSql = """
            SELECT
                SUM(CASE WHEN IsActive = 1 THEN 1 ELSE 0 END),
                SUM(CASE WHEN IsActive = 0 THEN 1 ELSE 0 END)
            FROM Users
            WHERE [Role] <> N'BusinessAdmin' AND OrgId IS NOT NULL;
            """;

        await using var countCommand = new SqlCommand(countSql, connection);
        await using var countReader = await countCommand.ExecuteReaderAsync();
        var active = 0;
        var inactive = 0;
        if (await countReader.ReadAsync())
        {
            active = countReader.IsDBNull(0) ? 0 : countReader.GetInt32(0);
            inactive = countReader.IsDBNull(1) ? 0 : countReader.GetInt32(1);
        }

        await countReader.CloseAsync();

        const string roleSql = """
            SELECT [Role], COUNT(*)
            FROM Users
            WHERE IsActive = 1
              AND [Role] <> N'BusinessAdmin'
              AND OrgId IS NOT NULL
            GROUP BY [Role]
            ORDER BY COUNT(*) DESC;
            """;

        await using var roleCommand = new SqlCommand(roleSql, connection);
        await using var roleReader = await roleCommand.ExecuteReaderAsync();
        var byRole = new List<NamedCount>();
        while (await roleReader.ReadAsync())
        {
            var roleCode = roleReader.GetString(0);
            byRole.Add(new NamedCount
            {
                Name = FormatRoleLabel(roleCode),
                Count = roleReader.GetInt32(1)
            });
        }

        return (active, inactive, byRole);
    }

    private static string FormatRoleLabel(string roleCode) => roleCode switch
    {
        UserRoles.ProjectAdmin => "Project admin",
        UserRoles.ReadOnly => "Reader",
        _ => roleCode
    };

    public async Task<IReadOnlyList<ProjectSummary>> GetProjectsListAsync()
    {
        if (IsPlatformActorWithoutOrgScope())
        {
            return Array.Empty<ProjectSummary>();
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        var actorUserId = GetActorUserId();
        var projects = await GetProjectSummariesAsync(connection);
        if (projects.Count == 0)
        {
            return Array.Empty<ProjectSummary>();
        }

        var issues = await GetIssueSummariesAsync(connection, null, null, null, actorUserId: actorUserId);
        foreach (var issue in issues)
        {
            if (!projects.TryGetValue(issue.ProjectKey, out var project))
            {
                continue;
            }

            if (issue.Status == IssueStatusExtensions.Done)
            {
                project.DoneIssueCount++;
            }
            else
            {
                project.OpenIssueCount++;
            }
        }

        return projects.Values.OrderBy(x => x.Name).ToList();
    }

    public async Task<ProjectBoard?> GetProjectBoardAsync(int projectId, int? filterAssigneeUserId = null)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        var actorUserId = GetActorUserId();

        const string sql = """
            SELECT p.Id, p.[Key], p.[Name], p.[Description], p.DeliveryModel,
                   CONCAT(u.FirstName, ' ', u.LastName) AS LeadName
            FROM Projects p
            INNER JOIN Users u ON u.Id = p.LeadUserId
            WHERE p.Id = @Id
              AND (@OrgId IS NULL OR p.OrgId = @OrgId)
              AND (@ActorUserId IS NULL OR EXISTS (
                    SELECT 1
                    FROM UserProjectRights upr
                    WHERE upr.ProjectId = p.Id
                      AND upr.UserId = @ActorUserId
              ));
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Id", projectId);
        command.Parameters.Add("@ActorUserId", SqlDbType.Int).Value = actorUserId ?? (object)DBNull.Value;
        command.Parameters.Add("@OrgId", SqlDbType.Int).Value = GetActorOrgId() ?? (object)DBNull.Value;

        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        var project = new ProjectBoard
        {
            Id = reader.GetInt32(0),
            Key = reader.GetString(1),
            Name = reader.GetString(2),
            Description = reader.GetString(3),
            DeliveryModel = reader.GetString(4),
            Lead = reader.GetString(5)
        };

        await reader.CloseAsync();

        project.Contributors.AddRange(await GetProjectContributorsAsync(connection, projectId));

        var issues = await GetIssueSummariesAsync(connection, null, null, projectId, actorUserId: actorUserId);
        if (filterAssigneeUserId is int onlyAssignee && onlyAssignee > 0)
        {
            issues = issues.Where(x => x.AssigneeUserId == onlyAssignee).ToList();
        }

        var workflow = await GetProjectWorkflowAsync(projectId);
        var workflowKeys = workflow.Statuses.Select(s => s.Key).ToList();
        var workflowKeySet = workflowKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Columns follow the stored workflow order. Any stray statuses already present on issues are appended.
        var extraKeys = issues
            .Select(i => i.Status)
            .Where(s => !string.IsNullOrWhiteSpace(s) && !workflowKeySet.Contains(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var orderedKeys = workflowKeys.Concat(extraKeys).ToList();
        project.Columns.AddRange(orderedKeys.Select(token => new BoardColumn
        {
            Status = token,
            Issues = issues.Where(x => string.Equals(x.Status, token, StringComparison.OrdinalIgnoreCase)).ToList()
        }));

        var backlogKey = orderedKeys.FirstOrDefault() ?? IssueStatusExtensions.Backlog;
        project.Backlog.AddRange(issues.Where(x => string.Equals(x.Status, backlogKey, StringComparison.OrdinalIgnoreCase)));
        return project;
    }

    public async Task<int> CreateProjectAsync(ProjectCreateInput input)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        var key = input.Key.Trim().ToUpperInvariant();

        const string existsSql = "SELECT COUNT(*) FROM Projects WHERE [Key] = @Key;";
        await using var existsCommand = new SqlCommand(existsSql, connection);
        existsCommand.Parameters.AddWithValue("@Key", key);
        if (Convert.ToInt32(await existsCommand.ExecuteScalarAsync()) > 0)
        {
            throw new InvalidOperationException("Project key already exists.");
        }

        var leadUserId = await ResolveUserIdByDisplayNameAsync(connection, null, input.Lead.Trim(), "project lead");
        var by = (object?)GetActorUserId() ?? DBNull.Value;
        var orgId = GetActorOrgId()
            ?? throw new InvalidOperationException("Cannot create a project without an organization context.");

        const string insertSql = """
            INSERT INTO Projects ([Key], [Name], [Description], LeadUserId, DeliveryModel, OrgId, CreatedBy, UpdatedBy, CreatedUtc, UpdatedUtc)
            VALUES (@Key, @Name, @Description, @LeadUserId, @DeliveryModel, @OrgId, @CreatedBy, NULL, SYSUTCDATETIME(), NULL);
            SELECT CAST(SCOPE_IDENTITY() AS INT);
            """;

        await using var command = new SqlCommand(insertSql, connection);
        command.Parameters.AddWithValue("@Key", key);
        command.Parameters.AddWithValue("@Name", input.Name.Trim());
        command.Parameters.AddWithValue("@Description", input.Description.Trim());
        command.Parameters.AddWithValue("@LeadUserId", leadUserId);
        command.Parameters.AddWithValue("@DeliveryModel", NormalizeDeliveryModel(input.DeliveryModel));
        command.Parameters.AddWithValue("@OrgId", orgId);
        command.Parameters.AddWithValue("@CreatedBy", by);
        var projectId = Convert.ToInt32(await command.ExecuteScalarAsync());

        await GrantDefaultProjectAccessOnCreateAsync(
            connection,
            null,
            projectId,
            leadUserId,
            GetActorUserId(),
            by);

        return projectId;
    }

    private static async Task GrantDefaultProjectAccessOnCreateAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        int projectId,
        int leadUserId,
        int? creatorUserId,
        object createdBy)
    {
        const string rightsSql = """
            INSERT INTO UserProjectRights (UserId, ProjectId, CreatedUtc, CreatedBy)
            SELECT DISTINCT u.Id, @ProjectId, SYSUTCDATETIME(), @CreatedBy
            FROM Users u
            INNER JOIN Projects p ON p.Id = @ProjectId
            WHERE u.IsActive = 1
              AND (
                  u.Id = @LeadUserId
                  OR (@CreatorUserId IS NOT NULL AND u.Id = @CreatorUserId)
                  OR (u.[Role] = @AdminRole AND u.OrgId = p.OrgId)
              )
              AND NOT EXISTS (
                  SELECT 1
                  FROM UserProjectRights upr
                  WHERE upr.UserId = u.Id
                    AND upr.ProjectId = @ProjectId
              );
            """;

        await using var rightsCmd = transaction is null
            ? new SqlCommand(rightsSql, connection)
            : new SqlCommand(rightsSql, connection, transaction);
        rightsCmd.Parameters.AddWithValue("@ProjectId", projectId);
        rightsCmd.Parameters.AddWithValue("@LeadUserId", leadUserId);
        rightsCmd.Parameters.Add("@CreatorUserId", SqlDbType.Int).Value =
            creatorUserId is int id && id > 0 ? id : DBNull.Value;
        rightsCmd.Parameters.AddWithValue("@AdminRole", UserRoles.Admin);
        rightsCmd.Parameters.AddWithValue("@CreatedBy", createdBy);
        await rightsCmd.ExecuteNonQueryAsync();
    }

    public async Task<ProjectForEdit?> GetProjectForEditAsync(int projectId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT p.Id, p.[Key], p.[Name], p.[Description], p.DeliveryModel, CONCAT(u.FirstName, N' ', u.LastName) AS LeadName
            FROM Projects p
            INNER JOIN Users u ON u.Id = p.LeadUserId
            WHERE p.Id = @Id AND p.IsActive = 1;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Id", projectId);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new ProjectForEdit
        {
            Id = reader.GetInt32(0),
            Key = reader.GetString(1),
            Name = reader.GetString(2),
            Description = reader.GetString(3),
            DeliveryModel = reader.GetString(4),
            Lead = reader.GetString(5)
        };
    }

    public async Task UpdateProjectAsync(int projectId, ProjectUpdateInput input)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        var leadUserId = await ResolveUserIdByDisplayNameAsync(connection, null, input.Lead.Trim(), "project lead");
        var by = (object?)GetActorUserId() ?? DBNull.Value;

        const string sql = """
            UPDATE Projects
            SET [Name] = @Name, [Description] = @Description, LeadUserId = @LeadUserId, DeliveryModel = @DeliveryModel, UpdatedUtc = SYSUTCDATETIME(), UpdatedBy = @UpdatedBy
            WHERE Id = @Id
              AND IsActive = 1
              AND (
                    ISNULL([Name], N'') <> ISNULL(@Name, N'')
                 OR ISNULL([Description], N'') <> ISNULL(@Description, N'')
                 OR ISNULL(LeadUserId, -1) <> ISNULL(@LeadUserId, -1)
                 OR ISNULL(DeliveryModel, N'') <> ISNULL(@DeliveryModel, N'')
              );
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Name", input.Name.Trim());
        command.Parameters.AddWithValue("@Description", input.Description.Trim());
        command.Parameters.AddWithValue("@LeadUserId", leadUserId);
        command.Parameters.AddWithValue("@DeliveryModel", NormalizeDeliveryModel(input.DeliveryModel));
        command.Parameters.AddWithValue("@UpdatedBy", by);
        command.Parameters.AddWithValue("@Id", projectId);
        if (await command.ExecuteNonQueryAsync() == 0)
        {
            throw new InvalidOperationException("Project was not found or could not be updated.");
        }
    }

    public async Task<IReadOnlyList<IssueSummary>> GetProjectWorkItemsAsync(int projectId, ProjectWorkItemFilter filter)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        var actorUserId = GetActorUserId();
        return await GetIssueSummariesAsync(
            connection,
            filter.Search,
            filter.Status,
            projectId,
            filter.IssueType,
            filter.Priority,
            filter.Assignee,
            actorUserId);
    }

    public async Task<ProjectWorkflowConfig> GetProjectWorkflowAsync(int projectId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string projectExistsSql = "SELECT COUNT(*) FROM Projects WHERE Id = @Id AND IsActive = 1;";
        await using var existsCmd = new SqlCommand(projectExistsSql, connection);
        existsCmd.Parameters.AddWithValue("@Id", projectId);
        if (Convert.ToInt32(await existsCmd.ExecuteScalarAsync()) == 0)
        {
            throw new InvalidOperationException("Project was not found.");
        }

        const string sql = "SELECT WorkflowJson FROM ProjectWorkflows WHERE ProjectId = @ProjectId;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        var raw = await command.ExecuteScalarAsync() as string;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return ProjectWorkflowConfig.CreateDefault();
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<ProjectWorkflowConfig>(raw, WorkflowJsonOptions);
            return NormalizeWorkflowConfig(parsed);
        }
        catch
        {
            return ProjectWorkflowConfig.CreateDefault();
        }
    }

    public async Task SaveProjectWorkflowAsync(int projectId, ProjectWorkflowConfig config)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        var normalized = NormalizeWorkflowConfig(config);
        var serialized = JsonSerializer.Serialize(normalized, WorkflowJsonOptions);
        var by = (object?)GetActorUserId() ?? DBNull.Value;

        const string upsertSql = """
            MERGE ProjectWorkflows AS target
            USING (SELECT @ProjectId AS ProjectId) AS source
            ON target.ProjectId = source.ProjectId
            WHEN MATCHED THEN
                UPDATE SET
                    WorkflowJson = @WorkflowJson,
                    UpdatedUtc = SYSUTCDATETIME(),
                    UpdatedBy = @UpdatedBy
            WHEN NOT MATCHED THEN
                INSERT (ProjectId, WorkflowJson, CreatedUtc, UpdatedUtc, CreatedBy, UpdatedBy)
                VALUES (@ProjectId, @WorkflowJson, SYSUTCDATETIME(), NULL, @CreatedBy, NULL);
            """;

        await using var command = new SqlCommand(upsertSql, connection);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        command.Parameters.AddWithValue("@WorkflowJson", serialized);
        command.Parameters.AddWithValue("@CreatedBy", by);
        command.Parameters.AddWithValue("@UpdatedBy", by);
        await command.ExecuteNonQueryAsync();
    }

    public async Task CreateUserAsync(UserCreateInput input)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        var email = input.Email.Trim().ToLowerInvariant();

        const string existsSql = "SELECT COUNT(*) FROM Users WHERE Email = @Email;";
        await using var existsCommand = new SqlCommand(existsSql, connection);
        existsCommand.Parameters.AddWithValue("@Email", email);
        if (Convert.ToInt32(await existsCommand.ExecuteScalarAsync()) > 0)
        {
            throw new InvalidOperationException("An account with this email already exists.");
        }

        var actorOrgId = GetActorOrgId();
        var resolvedRole = await ResolveRoleFromDatabaseAsync(connection, null, input.Role);
        if (resolvedRole is null)
        {
            throw new InvalidOperationException("Unknown or invalid role. Assign a role that exists in the Roles table.");
        }

        if (string.Equals(resolvedRole, UserRoles.BusinessAdmin, StringComparison.OrdinalIgnoreCase)
            && !IsActorBusinessAdmin())
        {
            throw new InvalidOperationException("Only a Business Admin can create Business Admin accounts.");
        }

        if (!string.Equals(resolvedRole, UserRoles.BusinessAdmin, StringComparison.OrdinalIgnoreCase)
            && actorOrgId is null)
        {
            throw new InvalidOperationException("Cannot create a user without an organization context.");
        }

        const string insertSql = """
            INSERT INTO Users (FirstName, LastName, Designation, Email, PasswordHash, [Role], OrgId, CreatedUtc, UpdatedUtc, CreatedBy, UpdatedBy)
            VALUES (@FirstName, @LastName, @Designation, @Email, @PasswordHash, @Role, @OrgId, SYSUTCDATETIME(), NULL, NULL, NULL);
            SELECT CAST(SCOPE_IDENTITY() AS INT);
            """;

        await using var command = new SqlCommand(insertSql, connection);
        command.Parameters.AddWithValue("@FirstName", input.FirstName.Trim());
        command.Parameters.AddWithValue("@LastName", input.LastName.Trim());
        command.Parameters.AddWithValue("@Designation", input.Designation.Trim());
        command.Parameters.AddWithValue("@Email", email);
        command.Parameters.AddWithValue("@PasswordHash", BCrypt.Net.BCrypt.HashPassword(input.Password));
        command.Parameters.AddWithValue("@Role", resolvedRole);
        command.Parameters.Add("@OrgId", SqlDbType.Int).Value =
            string.Equals(resolvedRole, UserRoles.BusinessAdmin, StringComparison.OrdinalIgnoreCase)
                ? DBNull.Value
                : actorOrgId!.Value;
        var newId = Convert.ToInt32(await command.ExecuteScalarAsync());

        const string selfAuditSql = """
            UPDATE Users SET CreatedBy = Id WHERE Id = @Id AND CreatedBy IS NULL;
            """;
        await using var up = new SqlCommand(selfAuditSql, connection);
        up.Parameters.AddWithValue("@Id", newId);
        await up.ExecuteNonQueryAsync();
    }

    public async Task<int> CreateUserWithProjectRightsAsync(UserOnboardingInput input)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);
        await using var tx = await connection.BeginTransactionAsync();

        var email = input.Email.Trim().ToLowerInvariant();
        const string existsSql = "SELECT COUNT(*) FROM Users WHERE Email = @Email;";
        await using (var existsCommand = new SqlCommand(existsSql, connection, (SqlTransaction)tx))
        {
            existsCommand.Parameters.AddWithValue("@Email", email);
            if (Convert.ToInt32(await existsCommand.ExecuteScalarAsync()) > 0)
            {
                throw new InvalidOperationException("An account with this email already exists.");
            }
        }

        var resolvedRole =
            await ResolveRoleFromDatabaseAsync(connection, (SqlTransaction)tx, input.Role);
        if (resolvedRole is null)
        {
            throw new InvalidOperationException("Unknown or invalid role. Choose a role from the Roles list.");
        }

        if (string.Equals(resolvedRole, UserRoles.BusinessAdmin, StringComparison.OrdinalIgnoreCase)
            && !IsActorBusinessAdmin())
        {
            throw new InvalidOperationException("Only a Business Admin can create Business Admin accounts.");
        }

        var actorOrgId = GetActorOrgId();
        if (!string.Equals(resolvedRole, UserRoles.BusinessAdmin, StringComparison.OrdinalIgnoreCase)
            && actorOrgId is null)
        {
            throw new InvalidOperationException("Cannot create a user without an organization context.");
        }

        const string insertUserSql = """
            INSERT INTO Users (FirstName, LastName, Designation, Email, PasswordHash, [Role], OrgId, CreatedUtc, UpdatedUtc, CreatedBy, UpdatedBy)
            VALUES (@FirstName, @LastName, @Designation, @Email, @PasswordHash, @Role, @OrgId, SYSUTCDATETIME(), NULL, NULL, NULL);
            SELECT CAST(SCOPE_IDENTITY() AS INT);
            """;

        int newUserId;
        await using (var insertUser = new SqlCommand(insertUserSql, connection, (SqlTransaction)tx))
        {
            insertUser.Parameters.AddWithValue("@FirstName", input.FirstName.Trim());
            insertUser.Parameters.AddWithValue("@LastName", input.LastName.Trim());
            insertUser.Parameters.AddWithValue("@Designation", input.Designation.Trim());
            insertUser.Parameters.AddWithValue("@Email", email);
            insertUser.Parameters.AddWithValue("@PasswordHash", BCrypt.Net.BCrypt.HashPassword(input.Password));
            insertUser.Parameters.AddWithValue("@Role", resolvedRole);
            insertUser.Parameters.Add("@OrgId", SqlDbType.Int).Value =
                string.Equals(resolvedRole, UserRoles.BusinessAdmin, StringComparison.OrdinalIgnoreCase)
                    ? DBNull.Value
                    : actorOrgId!.Value;
            newUserId = Convert.ToInt32(await insertUser.ExecuteScalarAsync());
        }

        const string selfAuditSql = "UPDATE Users SET CreatedBy = Id WHERE Id = @Id AND CreatedBy IS NULL;";
        await using (var selfAudit = new SqlCommand(selfAuditSql, connection, (SqlTransaction)tx))
        {
            selfAudit.Parameters.AddWithValue("@Id", newUserId);
            await selfAudit.ExecuteNonQueryAsync();
        }

        if (input.ProjectIds.Count > 0)
        {
            const string insertProjectRightsSql = """
                INSERT INTO UserProjectRights (UserId, ProjectId, CreatedUtc, CreatedBy)
                SELECT @UserId, p.Id, SYSUTCDATETIME(), @ActorUserId
                FROM Projects p
                WHERE p.Id = @ProjectId AND p.IsActive = 1
                  AND (@OrgId IS NULL OR p.OrgId = @OrgId)
                AND NOT EXISTS (SELECT 1 FROM UserProjectRights upr WHERE upr.UserId = @UserId AND upr.ProjectId = p.Id);
                """;

            var actorUserId = (object?)GetActorUserId() ?? DBNull.Value;
            foreach (var projectId in input.ProjectIds.Distinct().Where(x => x > 0))
            {
                await using var rightsCmd = new SqlCommand(insertProjectRightsSql, connection, (SqlTransaction)tx);
                rightsCmd.Parameters.AddWithValue("@UserId", newUserId);
                rightsCmd.Parameters.AddWithValue("@ProjectId", projectId);
                rightsCmd.Parameters.AddWithValue("@ActorUserId", actorUserId);
                rightsCmd.Parameters.Add("@OrgId", SqlDbType.Int).Value = actorOrgId ?? (object)DBNull.Value;
                await rightsCmd.ExecuteNonQueryAsync();
            }
        }

        await tx.CommitAsync();
        return newUserId;
    }

    public async Task<bool> ValidateUserCredentialsAsync(string email, string password)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = "SELECT PasswordHash FROM Users WHERE Email = @Email AND IsActive = 1;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Email", email.Trim().ToLowerInvariant());
        var hash = (string?)await command.ExecuteScalarAsync();
        return !string.IsNullOrWhiteSpace(hash) && BCrypt.Net.BCrypt.Verify(password, hash);
    }

    public async Task ChangeUserPasswordAsync(int userId, string currentPassword, string newPassword)
    {
        if (userId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(userId));
        }

        if (string.IsNullOrWhiteSpace(currentPassword))
        {
            throw new InvalidOperationException("Current password is required.");
        }

        var newPasswordTrimmed = newPassword?.Trim();
        if (string.IsNullOrEmpty(newPasswordTrimmed) || newPasswordTrimmed.Length < 8)
        {
            throw new InvalidOperationException("New password must be at least 8 characters.");
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string selectSql = "SELECT PasswordHash FROM Users WHERE Id = @UserId AND IsActive = 1;";
        await using var selectCmd = new SqlCommand(selectSql, connection);
        selectCmd.Parameters.AddWithValue("@UserId", userId);
        var hash = (string?)await selectCmd.ExecuteScalarAsync();
        if (string.IsNullOrWhiteSpace(hash))
        {
            throw new InvalidOperationException("User was not found or is inactive.");
        }

        if (!BCrypt.Net.BCrypt.Verify(currentPassword, hash))
        {
            throw new InvalidOperationException("Current password is incorrect.");
        }

        if (BCrypt.Net.BCrypt.Verify(newPasswordTrimmed, hash))
        {
            throw new InvalidOperationException("New password must be different from your current password.");
        }

        const string updateSql = """
            UPDATE Users
            SET PasswordHash = @PasswordHash,
                UpdatedUtc = SYSUTCDATETIME(),
                UpdatedBy = @UpdatedBy
            WHERE Id = @UserId;
            """;

        var actorId = (object?)GetActorUserId() ?? userId;
        await using var updateCmd = new SqlCommand(updateSql, connection);
        updateCmd.Parameters.AddWithValue("@PasswordHash", BCrypt.Net.BCrypt.HashPassword(newPasswordTrimmed));
        updateCmd.Parameters.AddWithValue("@UpdatedBy", actorId);
        updateCmd.Parameters.AddWithValue("@UserId", userId);
        if (await updateCmd.ExecuteNonQueryAsync() != 1)
        {
            throw new InvalidOperationException("Password could not be updated.");
        }
    }

    public async Task<DailyTimesheetView> GetMyTimesheetAsync(int userId, DateTime workDate)
    {
        if (userId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(userId));
        }

        var normalizedDate = workDate.Date;

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT
                t.Id,
                t.ProjectId,
                ISNULL(t.ProjectName, N'') AS ProjectName,
                COALESCE(CONCAT(p.[Key], N' - ', p.[Name]), t.ProjectName, N'') AS ProjectLabel,
                t.WorkDate,
                ISNULL(t.Task, N'') AS Task,
                ISNULL(t.PlannedHours, 0) AS PlannedHours,
                t.Hours AS ActualHours,
                ISNULL(t.Status, N'') AS Status,
                ISNULL(t.Notes, N'') AS Notes
            FROM TimesheetEntries t
            LEFT JOIN Projects p ON p.Id = t.ProjectId
            WHERE t.UserId = @UserId
              AND t.WorkDate = @WorkDate
            ORDER BY ProjectLabel, t.Id;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@WorkDate", normalizedDate);
        await using var reader = await command.ExecuteReaderAsync();

        var entries = new List<TimesheetEntryRow>();
        while (await reader.ReadAsync())
        {
            entries.Add(new TimesheetEntryRow
            {
                Id = reader.GetInt32(0),
                ProjectId = reader.IsDBNull(1) ? null : reader.GetInt32(1),
                ProjectName = reader.GetString(2),
                ProjectLabel = reader.GetString(3),
                WorkDate = reader.GetDateTime(4).Date,
                Task = reader.GetString(5),
                PlannedHours = reader.GetDecimal(6),
                ActualHours = reader.GetDecimal(7),
                Status = reader.GetString(8),
                Notes = reader.GetString(9)
            });
        }

        return new DailyTimesheetView
        {
            WorkDate = normalizedDate,
            Entries = entries
        };
    }

    public async Task SaveMyTimesheetAsync(int userId, DateTime workDate, IReadOnlyList<TimesheetLineInput> lines)
    {
        if (userId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(userId));
        }

        var normalizedDate = workDate.Date;
        if (normalizedDate > DateTime.UtcNow.Date)
        {
            throw new InvalidOperationException("You cannot log time for a future date.");
        }

        var validLines = (lines ?? Array.Empty<TimesheetLineInput>())
            .Select(NormalizeTimesheetLine)
            .Where(l => (l.ActualHours ?? 0) > 0
                || !string.IsNullOrWhiteSpace(l.Task)
                || (l.PlannedHours ?? 0) > 0
                || !string.IsNullOrWhiteSpace(l.Status)
                || !string.IsNullOrWhiteSpace(l.Notes)
                || l.ProjectId > 0
                || !string.IsNullOrWhiteSpace(l.ProjectName))
            .Where(l => (l.ActualHours ?? 0) > 0 || (l.PlannedHours ?? 0) > 0 || !string.IsNullOrWhiteSpace(l.Task))
            .ToList();

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        var userRole = await GetUserRoleByIdAsync(connection, userId);
        if (string.Equals(userRole, UserRoles.Admin, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Administrators cannot log timesheets.");
        }

        await using var tx = await connection.BeginTransactionAsync();

        foreach (var line in validLines)
        {
            if (line.ProjectId > 0)
            {
                const string projectSql = "SELECT COUNT(*) FROM Projects WHERE Id = @ProjectId AND IsActive = 1;";
                await using var projectCmd = new SqlCommand(projectSql, connection, (SqlTransaction)tx);
                projectCmd.Parameters.AddWithValue("@ProjectId", line.ProjectId);
                if (Convert.ToInt32(await projectCmd.ExecuteScalarAsync()) != 1)
                {
                    throw new InvalidOperationException("One or more selected projects were not found or are inactive.");
                }
            }
            else if (string.IsNullOrWhiteSpace(line.ProjectName))
            {
                throw new InvalidOperationException("Enter a project name for rows that are not linked to an onboarded project.");
            }

            if ((line.ActualHours ?? 0) > 24 || (line.PlannedHours ?? 0) > 24)
            {
                throw new InvalidOperationException("Hours for a single row cannot exceed 24.");
            }

            if (!string.IsNullOrWhiteSpace(line.Status)
                && !TimesheetStatuses.All.Contains(line.Status, StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("One or more rows have an invalid status.");
            }
        }

        const string deleteSql = """
            DELETE FROM TimesheetEntries
            WHERE UserId = @UserId AND WorkDate = @WorkDate;
            """;

        await using (var deleteCmd = new SqlCommand(deleteSql, connection, (SqlTransaction)tx))
        {
            deleteCmd.Parameters.AddWithValue("@UserId", userId);
            deleteCmd.Parameters.AddWithValue("@WorkDate", normalizedDate);
            await deleteCmd.ExecuteNonQueryAsync();
        }

        if (validLines.Count > 0)
        {
            const string insertSql = """
                INSERT INTO TimesheetEntries (
                    UserId, ProjectId, ProjectName, WorkDate, Task, PlannedHours, Hours, Status, Notes,
                    CreatedUtc, UpdatedUtc, CreatedBy, UpdatedBy)
                VALUES (
                    @UserId, @ProjectId, @ProjectName, @WorkDate, @Task, @PlannedHours, @Hours, @Status, @Notes,
                    SYSUTCDATETIME(), SYSUTCDATETIME(), @ActorUserId, @ActorUserId);
                """;

            var actorId = (object?)GetActorUserId() ?? userId;
            foreach (var line in validLines)
            {
                await using var insertCmd = new SqlCommand(insertSql, connection, (SqlTransaction)tx);
                insertCmd.Parameters.AddWithValue("@UserId", userId);
                insertCmd.Parameters.Add("@ProjectId", SqlDbType.Int).Value = line.ProjectId > 0 ? line.ProjectId : DBNull.Value;
                insertCmd.Parameters.Add("@ProjectName", SqlDbType.NVarChar, 120).Value = line.ProjectId > 0
                    ? DBNull.Value
                    : line.ProjectName!.Trim();
                insertCmd.Parameters.AddWithValue("@WorkDate", normalizedDate);
                insertCmd.Parameters.Add("@Task", SqlDbType.NVarChar, 200).Value = (object?)line.Task?.Trim() ?? DBNull.Value;
                insertCmd.Parameters.Add("@PlannedHours", SqlDbType.Decimal).Value = (line.PlannedHours ?? 0) > 0 ? line.PlannedHours : DBNull.Value;
                insertCmd.Parameters.AddWithValue("@Hours", line.ActualHours ?? 0);
                insertCmd.Parameters.Add("@Status", SqlDbType.NVarChar, 32).Value = (object?)line.Status?.Trim() ?? DBNull.Value;
                insertCmd.Parameters.AddWithValue("@Notes", (object?)line.Notes?.Trim() ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("@ActorUserId", actorId);
                await insertCmd.ExecuteNonQueryAsync();
            }
        }

        await tx.CommitAsync();
    }

    public async Task<IReadOnlyList<LookupItem>> GetAllActiveProjectsForTimesheetAsync()
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT Id, CONCAT([Key], N' - ', [Name])
            FROM Projects
            WHERE IsActive = 1
            ORDER BY [Name];
            """;

        await using var command = new SqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var items = new List<LookupItem>();
        while (await reader.ReadAsync())
        {
            items.Add(new LookupItem
            {
                Id = reader.GetInt32(0),
                Label = reader.GetString(1)
            });
        }

        return items;
    }

    public async Task<bool> HasTimesheetHoursForDateAsync(int userId, DateTime workDate)
    {
        if (userId <= 0)
        {
            return false;
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT CASE WHEN ISNULL(SUM(Hours), 0) > 0 THEN 1 ELSE 0 END
            FROM TimesheetEntries
            WHERE UserId = @UserId AND WorkDate = @WorkDate;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@WorkDate", workDate.Date);
        return Convert.ToInt32(await command.ExecuteScalarAsync()) == 1;
    }

    public async Task<TimesheetReminderInfo> GetTimesheetReminderAsync(int userId, int reminderHourLocal)
    {
        if (userId <= 0)
        {
            return new TimesheetReminderInfo();
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        var userRole = await GetUserRoleByIdAsync(connection, userId);
        if (string.Equals(userRole, UserRoles.Admin, StringComparison.OrdinalIgnoreCase)
            || string.Equals(userRole, UserRoles.BusinessAdmin, StringComparison.OrdinalIgnoreCase))
        {
            return new TimesheetReminderInfo();
        }

        var now = DateTime.Now;
        var today = now.Date;
        var yesterday = today.AddDays(-1);
        var hourThreshold = Math.Clamp(reminderHourLocal, 0, 23);

        if (_timesheetCompliance.IsWeekend(today))
        {
            return new TimesheetReminderInfo();
        }

        if (!_timesheetCompliance.IsWeekend(yesterday)
            && !await HasTimesheetHoursForDateAsync(userId, yesterday))
        {
            return new TimesheetReminderInfo
            {
                Show = true,
                ReminderType = "yesterday",
                WorkDate = yesterday.ToString("yyyy-MM-dd"),
                Message = "You have not logged time for yesterday. Please fill in your timesheet when you can."
            };
        }

        if (now.Hour >= hourThreshold && !await HasTimesheetHoursForDateAsync(userId, today))
        {
            return new TimesheetReminderInfo
            {
                Show = true,
                ReminderType = "today",
                WorkDate = today.ToString("yyyy-MM-dd"),
                Message = "Please log your time for today before you wrap up."
            };
        }

        return new TimesheetReminderInfo();
    }

    private static TimesheetLineInput NormalizeTimesheetLine(TimesheetLineInput line)
    {
        var projectName = line.ProjectName?.Trim();
        var task = line.Task?.Trim();
        var status = line.Status?.Trim();
        var matchedStatus = TimesheetStatuses.All.FirstOrDefault(s => string.Equals(s, status, StringComparison.OrdinalIgnoreCase));

        return new TimesheetLineInput
        {
            ProjectId = line.ProjectId > 0 ? line.ProjectId : 0,
            ProjectName = string.IsNullOrWhiteSpace(projectName) ? null : projectName,
            Task = string.IsNullOrWhiteSpace(task) ? null : task,
            PlannedHours = line.PlannedHours,
            ActualHours = line.ActualHours,
            Status = matchedStatus,
            Notes = line.Notes
        };
    }

    public async Task<TeamTimesheetPageData> GetTeamTimesheetsAsync(int actorUserId, DateTime workDate, int? projectId)
    {
        if (actorUserId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(actorUserId));
        }

        var normalizedDate = workDate.Date;

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        var actorRole = await GetUserRoleByIdAsync(connection, actorUserId);
        var isAdmin = string.Equals(actorRole, UserRoles.Admin, StringComparison.OrdinalIgnoreCase);

        var projectOptions = new List<LookupItem>();
        const string projectsSql = """
            SELECT DISTINCT p.Id, CONCAT(p.[Key], N' - ', p.[Name]) AS ProjectLabel
            FROM Projects p
            WHERE p.IsActive = 1
              AND (
                    @IsAdmin = 1
                    OR EXISTS (
                        SELECT 1
                        FROM UserProjectRights upr
                        WHERE upr.ProjectId = p.Id
                          AND upr.UserId = @ActorUserId
                    )
              )
            ORDER BY ProjectLabel;
            """;

        await using (var projectsCmd = new SqlCommand(projectsSql, connection))
        {
            projectsCmd.Parameters.AddWithValue("@IsAdmin", isAdmin ? 1 : 0);
            projectsCmd.Parameters.AddWithValue("@ActorUserId", actorUserId);
            await using var projectsReader = await projectsCmd.ExecuteReaderAsync();
            while (await projectsReader.ReadAsync())
            {
                projectOptions.Add(new LookupItem
                {
                    Id = projectsReader.GetInt32(0),
                    Label = projectsReader.GetString(1)
                });
            }
        }

        if (projectId is > 0 && projectOptions.All(p => p.Id != projectId))
        {
            projectId = null;
        }

        const string entriesSql = """
            SELECT
                t.UserId,
                LTRIM(RTRIM(CONCAT(u.FirstName, N' ', u.LastName))) AS UserName,
                u.Email,
                t.ProjectId,
                COALESCE(CONCAT(p.[Key], N' - ', p.[Name]), t.ProjectName, N'') AS ProjectLabel,
                t.WorkDate,
                ISNULL(t.Task, N'') AS Task,
                ISNULL(t.PlannedHours, 0) AS PlannedHours,
                t.Hours AS ActualHours,
                ISNULL(t.Status, N'') AS Status,
                ISNULL(t.Notes, N'') AS Notes
            FROM TimesheetEntries t
            INNER JOIN Users u ON u.Id = t.UserId
            LEFT JOIN Projects p ON p.Id = t.ProjectId
            WHERE t.WorkDate = @WorkDate
              AND u.[Role] <> @AdminRole
              AND (t.Hours > 0 OR ISNULL(t.PlannedHours, 0) > 0 OR ISNULL(t.Task, N'') <> N'')
              AND (
                    @IsAdmin = 1
                    OR t.ProjectId IS NULL
                    OR EXISTS (
                        SELECT 1
                        FROM UserProjectRights upr
                        WHERE upr.ProjectId = t.ProjectId
                          AND upr.UserId = @ActorUserId
                    )
              )
              AND (@ProjectId IS NULL OR t.ProjectId = @ProjectId)
            ORDER BY UserName, ProjectLabel, t.Id;
            """;

        var entries = new List<TeamTimesheetRow>();
        await using (var entriesCmd = new SqlCommand(entriesSql, connection))
        {
            entriesCmd.Parameters.AddWithValue("@WorkDate", normalizedDate);
            entriesCmd.Parameters.AddWithValue("@IsAdmin", isAdmin ? 1 : 0);
            entriesCmd.Parameters.AddWithValue("@AdminRole", UserRoles.Admin);
            entriesCmd.Parameters.AddWithValue("@ActorUserId", actorUserId);
            entriesCmd.Parameters.Add("@ProjectId", SqlDbType.Int).Value = projectId ?? (object)DBNull.Value;
            await using var entriesReader = await entriesCmd.ExecuteReaderAsync();
            while (await entriesReader.ReadAsync())
            {
                entries.Add(new TeamTimesheetRow
                {
                    UserId = entriesReader.GetInt32(0),
                    UserName = entriesReader.GetString(1),
                    UserEmail = entriesReader.GetString(2),
                    ProjectId = entriesReader.IsDBNull(3) ? null : entriesReader.GetInt32(3),
                    ProjectLabel = entriesReader.GetString(4),
                    WorkDate = entriesReader.GetDateTime(5).Date,
                    Task = entriesReader.GetString(6),
                    PlannedHours = entriesReader.GetDecimal(7),
                    ActualHours = entriesReader.GetDecimal(8),
                    Status = entriesReader.GetString(9),
                    Notes = entriesReader.GetString(10)
                });
            }
        }

        const string missingSql = """
            SELECT
                u.Id,
                LTRIM(RTRIM(CONCAT(u.FirstName, N' ', u.LastName))) AS UserName,
                u.Email
            FROM Users u
            WHERE u.IsActive = 1
              AND u.[Role] <> @AdminRole
              AND NOT EXISTS (
                    SELECT 1
                    FROM TimesheetEntries t
                    WHERE t.UserId = u.Id
                      AND t.WorkDate = @WorkDate
                      AND t.Hours > 0
              )
            ORDER BY UserName, u.Id;
            """;

        var missingUsers = new List<TimesheetMissingUser>();
        await using (var missingCmd = new SqlCommand(missingSql, connection))
        {
            missingCmd.Parameters.AddWithValue("@WorkDate", normalizedDate);
            missingCmd.Parameters.AddWithValue("@AdminRole", UserRoles.Admin);
            await using var missingReader = await missingCmd.ExecuteReaderAsync();
            while (await missingReader.ReadAsync())
            {
                missingUsers.Add(new TimesheetMissingUser
                {
                    UserId = missingReader.GetInt32(0),
                    UserName = missingReader.GetString(1),
                    UserEmail = missingReader.GetString(2)
                });
            }
        }

        return new TeamTimesheetPageData
        {
            WorkDate = normalizedDate,
            ProjectId = projectId,
            ProjectOptions = projectOptions,
            Entries = entries,
            MissingUsers = missingUsers
        };
    }

    public async Task<TeamWeeklyTimesheetPageData> GetTeamWeeklyTimesheetsAsync(
        int actorUserId,
        DateTime weekStart,
        int? memberUserId,
        int? projectId)
    {
        if (actorUserId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(actorUserId));
        }

        var normalizedWeekStart = GetWeekStartMonday(weekStart.Date);
        var normalizedWeekEnd = normalizedWeekStart.AddDays(6);
        var today = DateTime.UtcNow.Date;
        var isCurrentWeek = normalizedWeekStart <= today && today <= normalizedWeekEnd;

        var days = Enumerable.Range(0, 7)
            .Select(offset =>
            {
                var date = normalizedWeekStart.AddDays(offset);
                return new TeamWeeklyDayColumn
                {
                    Date = date,
                    DayLabel = date.ToString("ddd").ToUpperInvariant(),
                    DateLabel = date.ToString("MMM d").ToUpperInvariant(),
                    IsToday = date == today,
                    IsFuture = date > today
                };
            })
            .ToList();

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        var actorRole = await GetUserRoleByIdAsync(connection, actorUserId);
        var isAdmin = string.Equals(actorRole, UserRoles.Admin, StringComparison.OrdinalIgnoreCase);

        var projectOptions = new List<LookupItem>();
        const string projectsSql = """
            SELECT DISTINCT p.Id, CONCAT(p.[Key], N' - ', p.[Name]) AS ProjectLabel
            FROM Projects p
            WHERE p.IsActive = 1
              AND (
                    @IsAdmin = 1
                    OR EXISTS (
                        SELECT 1
                        FROM UserProjectRights upr
                        WHERE upr.ProjectId = p.Id
                          AND upr.UserId = @ActorUserId
                    )
              )
            ORDER BY ProjectLabel;
            """;

        await using (var projectsCmd = new SqlCommand(projectsSql, connection))
        {
            projectsCmd.Parameters.AddWithValue("@IsAdmin", isAdmin ? 1 : 0);
            projectsCmd.Parameters.AddWithValue("@ActorUserId", actorUserId);
            await using var projectsReader = await projectsCmd.ExecuteReaderAsync();
            while (await projectsReader.ReadAsync())
            {
                projectOptions.Add(new LookupItem
                {
                    Id = projectsReader.GetInt32(0),
                    Label = projectsReader.GetString(1)
                });
            }
        }

        if (projectId is > 0 && projectOptions.All(p => p.Id != projectId))
        {
            projectId = null;
        }

        const string membersSql = """
            SELECT
                u.Id,
                LTRIM(RTRIM(CONCAT(u.FirstName, N' ', u.LastName))) AS UserName,
                u.Email,
                u.Designation
            FROM Users u
            WHERE u.IsActive = 1
              AND u.[Role] <> @AdminRole
            ORDER BY UserName, u.Id;
            """;

        var teamMembers = new List<(int UserId, string UserName, string UserEmail, string Designation)>();
        await using (var membersCmd = new SqlCommand(membersSql, connection))
        {
            membersCmd.Parameters.AddWithValue("@AdminRole", UserRoles.Admin);
            await using var membersReader = await membersCmd.ExecuteReaderAsync();
            while (await membersReader.ReadAsync())
            {
                teamMembers.Add((
                    membersReader.GetInt32(0),
                    membersReader.GetString(1),
                    membersReader.GetString(2),
                    membersReader.GetString(3)));
            }
        }

        var memberOptions = teamMembers
            .Select(m => new LookupItem { Id = m.UserId, Label = m.UserName })
            .ToList();

        if (memberUserId is > 0 && teamMembers.All(m => m.UserId != memberUserId))
        {
            memberUserId = null;
        }

        const string entriesSql = """
            SELECT
                t.UserId,
                t.ProjectId,
                COALESCE(CONCAT(p.[Key], N' - ', p.[Name]), t.ProjectName, N'') AS ProjectLabel,
                t.WorkDate,
                ISNULL(t.Task, N'') AS Task,
                t.Hours AS ActualHours,
                ISNULL(t.Status, N'') AS Status
            FROM TimesheetEntries t
            INNER JOIN Users u ON u.Id = t.UserId
            LEFT JOIN Projects p ON p.Id = t.ProjectId
            WHERE t.WorkDate >= @WeekStart
              AND t.WorkDate <= @WeekEnd
              AND u.[Role] <> @AdminRole
              AND (t.Hours > 0 OR ISNULL(t.PlannedHours, 0) > 0 OR ISNULL(t.Task, N'') <> N'')
              AND (
                    @IsAdmin = 1
                    OR t.ProjectId IS NULL
                    OR EXISTS (
                        SELECT 1
                        FROM UserProjectRights upr
                        WHERE upr.ProjectId = t.ProjectId
                          AND upr.UserId = @ActorUserId
                    )
              )
              AND (@ProjectId IS NULL OR t.ProjectId = @ProjectId)
              AND (@MemberUserId IS NULL OR t.UserId = @MemberUserId)
            ORDER BY t.UserId, ProjectLabel, t.Task, t.WorkDate, t.Id;
            """;

        var entries = new List<(int UserId, int? ProjectId, string ProjectLabel, DateTime WorkDate, string Task, decimal ActualHours, string Status)>();
        await using (var entriesCmd = new SqlCommand(entriesSql, connection))
        {
            entriesCmd.Parameters.AddWithValue("@WeekStart", normalizedWeekStart);
            entriesCmd.Parameters.AddWithValue("@WeekEnd", normalizedWeekEnd);
            entriesCmd.Parameters.AddWithValue("@IsAdmin", isAdmin ? 1 : 0);
            entriesCmd.Parameters.AddWithValue("@AdminRole", UserRoles.Admin);
            entriesCmd.Parameters.AddWithValue("@ActorUserId", actorUserId);
            entriesCmd.Parameters.Add("@ProjectId", SqlDbType.Int).Value = projectId ?? (object)DBNull.Value;
            entriesCmd.Parameters.Add("@MemberUserId", SqlDbType.Int).Value = memberUserId ?? (object)DBNull.Value;
            await using var entriesReader = await entriesCmd.ExecuteReaderAsync();
            while (await entriesReader.ReadAsync())
            {
                entries.Add((
                    entriesReader.GetInt32(0),
                    entriesReader.IsDBNull(1) ? null : entriesReader.GetInt32(1),
                    entriesReader.GetString(2),
                    entriesReader.GetDateTime(3).Date,
                    entriesReader.GetString(4),
                    entriesReader.GetDecimal(5),
                    entriesReader.GetString(6)));
            }
        }

        var entriesByUser = entries
            .GroupBy(e => e.UserId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var members = new List<TeamWeeklyMemberRow>();
        foreach (var member in teamMembers)
        {
            if (memberUserId is > 0 && member.UserId != memberUserId)
            {
                continue;
            }

            var userEntries = entriesByUser.GetValueOrDefault(member.UserId) ?? [];
            var memberDailyHours = new decimal[7];
            foreach (var entry in userEntries)
            {
                var dayIndex = (entry.WorkDate - normalizedWeekStart).Days;
                if (dayIndex is >= 0 and < 7)
                {
                    memberDailyHours[dayIndex] += entry.ActualHours;
                }
            }

            var taskRows = userEntries
                .GroupBy(e => $"{e.ProjectId}|{e.ProjectLabel}|{e.Task}", StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.First().ProjectLabel, StringComparer.OrdinalIgnoreCase)
                .ThenBy(g => g.First().Task, StringComparer.OrdinalIgnoreCase)
                .Select(group =>
                {
                    var taskDailyHours = new decimal[7];
                    foreach (var entry in group)
                    {
                        var dayIndex = (entry.WorkDate - normalizedWeekStart).Days;
                        if (dayIndex is >= 0 and < 7)
                        {
                            taskDailyHours[dayIndex] += entry.ActualHours;
                        }
                    }

                    var status = group
                        .Select(e => e.Status)
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .GroupBy(s => s, StringComparer.OrdinalIgnoreCase)
                        .OrderByDescending(g => g.Count())
                        .Select(g => g.Key)
                        .FirstOrDefault() ?? string.Empty;

                    var first = group.First();
                    return new TeamWeeklyTaskRow
                    {
                        Task = string.IsNullOrWhiteSpace(first.Task) ? "Untitled task" : first.Task,
                        ProjectLabel = first.ProjectLabel,
                        Status = status,
                        DailyHours = taskDailyHours
                    };
                })
                .Where(t => t.WeeklyTotal > 0)
                .ToList();

            members.Add(new TeamWeeklyMemberRow
            {
                UserId = member.UserId,
                UserName = member.UserName,
                UserEmail = member.UserEmail,
                Designation = member.Designation,
                DailyHours = memberDailyHours,
                Tasks = taskRows
            });
        }

        return new TeamWeeklyTimesheetPageData
        {
            WeekStart = normalizedWeekStart,
            WeekEnd = normalizedWeekEnd,
            IsCurrentWeek = isCurrentWeek,
            MemberUserId = memberUserId,
            ProjectId = projectId,
            Days = days,
            ProjectOptions = projectOptions,
            MemberOptions = memberOptions,
            Members = members
        };
    }

    public async Task<IReadOnlyList<TimesheetExportRow>> GetTimesheetExportRowsAsync(
        int actorUserId,
        DateTime dateFrom,
        DateTime dateTo,
        int? memberUserId,
        int? projectId)
    {
        if (actorUserId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(actorUserId));
        }

        var normalizedFrom = dateFrom.Date;
        var normalizedTo = dateTo.Date;
        if (normalizedFrom > normalizedTo)
        {
            (normalizedFrom, normalizedTo) = (normalizedTo, normalizedFrom);
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        var actorRole = await GetUserRoleByIdAsync(connection, actorUserId);
        var isAdmin = string.Equals(actorRole, UserRoles.Admin, StringComparison.OrdinalIgnoreCase);

        if (projectId is > 0)
        {
            const string projectAccessSql = """
                SELECT COUNT(*)
                FROM Projects p
                WHERE p.Id = @ProjectId
                  AND p.IsActive = 1
                  AND (
                        @IsAdmin = 1
                        OR EXISTS (
                            SELECT 1
                            FROM UserProjectRights upr
                            WHERE upr.ProjectId = p.Id
                              AND upr.UserId = @ActorUserId
                        )
                  );
                """;

            await using var projectAccessCmd = new SqlCommand(projectAccessSql, connection);
            projectAccessCmd.Parameters.AddWithValue("@ProjectId", projectId.Value);
            projectAccessCmd.Parameters.AddWithValue("@IsAdmin", isAdmin ? 1 : 0);
            projectAccessCmd.Parameters.AddWithValue("@ActorUserId", actorUserId);
            if (Convert.ToInt32(await projectAccessCmd.ExecuteScalarAsync()) != 1)
            {
                projectId = null;
            }
        }

        const string exportSql = """
            SELECT
                t.WorkDate,
                LTRIM(RTRIM(CONCAT(u.FirstName, N' ', u.LastName))) AS ResourceName,
                COALESCE(CONCAT(p.[Key], N' - ', p.[Name]), t.ProjectName, N'') AS ProjectLabel,
                ISNULL(t.Task, N'') AS Task,
                ISNULL(t.PlannedHours, 0) AS PlannedHours,
                t.Hours AS ActualHours,
                ISNULL(t.Status, N'') AS Status,
                ISNULL(t.Notes, N'') AS Notes
            FROM TimesheetEntries t
            INNER JOIN Users u ON u.Id = t.UserId
            LEFT JOIN Projects p ON p.Id = t.ProjectId
            WHERE t.WorkDate >= @DateFrom
              AND t.WorkDate <= @DateTo
              AND u.[Role] <> @AdminRole
              AND (t.Hours > 0 OR ISNULL(t.PlannedHours, 0) > 0 OR ISNULL(t.Task, N'') <> N'')
              AND (
                    @IsAdmin = 1
                    OR t.ProjectId IS NULL
                    OR EXISTS (
                        SELECT 1
                        FROM UserProjectRights upr
                        WHERE upr.ProjectId = t.ProjectId
                          AND upr.UserId = @ActorUserId
                    )
              )
              AND (@ProjectId IS NULL OR t.ProjectId = @ProjectId)
              AND (@MemberUserId IS NULL OR t.UserId = @MemberUserId)
            ORDER BY t.WorkDate, ResourceName, ProjectLabel, t.Id;
            """;

        var rows = new List<TimesheetExportRow>();
        await using var command = new SqlCommand(exportSql, connection);
        command.Parameters.AddWithValue("@DateFrom", normalizedFrom);
        command.Parameters.AddWithValue("@DateTo", normalizedTo);
        command.Parameters.AddWithValue("@IsAdmin", isAdmin ? 1 : 0);
        command.Parameters.AddWithValue("@AdminRole", UserRoles.Admin);
        command.Parameters.AddWithValue("@ActorUserId", actorUserId);
        command.Parameters.Add("@ProjectId", SqlDbType.Int).Value = projectId ?? (object)DBNull.Value;
        command.Parameters.Add("@MemberUserId", SqlDbType.Int).Value = memberUserId ?? (object)DBNull.Value;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new TimesheetExportRow
            {
                WorkDate = reader.GetDateTime(0).Date,
                ResourceName = reader.GetString(1),
                ProjectLabel = reader.GetString(2),
                Task = reader.GetString(3),
                PlannedHours = reader.GetDecimal(4),
                ActualHours = reader.GetDecimal(5),
                Status = reader.GetString(6),
                Notes = reader.GetString(7)
            });
        }

        return rows;
    }

    private static DateTime GetWeekStartMonday(DateTime date)
    {
        var diff = ((int)date.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
        return date.AddDays(-diff).Date;
    }

    private static async Task<string?> GetUserRoleByIdAsync(SqlConnection connection, int userId)
    {
        const string sql = "SELECT [Role] FROM Users WHERE Id = @UserId;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@UserId", userId);
        return (string?)await command.ExecuteScalarAsync();
    }

    public async Task<int?> GetUserIdByEmailAsync(string email)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = "SELECT Id FROM Users WHERE Email = @Email AND IsActive = 1;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Email", email.Trim().ToLowerInvariant());
        var result = await command.ExecuteScalarAsync();
        if (result is null || result == DBNull.Value)
        {
            return null;
        }

        return Convert.ToInt32(result);
    }

    public async Task<string?> GetUserEmailByIdAsync(int userId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = "SELECT Email FROM Users WHERE Id = @Id;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Id", userId);
        var result = await command.ExecuteScalarAsync();
        return result is string s ? s : null;
    }

    public async Task<string?> GetUserRoleByEmailAsync(string email)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = "SELECT [Role] FROM Users WHERE Email = @Email AND IsActive = 1;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Email", email.Trim().ToLowerInvariant());
        var result = await command.ExecuteScalarAsync();
        return result is string role && !string.IsNullOrWhiteSpace(role) ? role : null;
    }

    public async Task<IReadOnlyList<RoleListItem>> GetSystemRolesAsync()
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT [Code], [Name]
            FROM Roles
            WHERE (@IncludeBusinessAdmin = 1 OR [Code] <> N'BusinessAdmin')
            ORDER BY [Name], [Code];
            """;

        var list = new List<RoleListItem>();
        await using var cmd = new SqlCommand(sql, connection);
        cmd.Parameters.AddWithValue("@IncludeBusinessAdmin", IsActorBusinessAdmin() ? 1 : 0);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var code = reader.GetString(0);
            var name = reader.IsDBNull(1) ? code : reader.GetString(1);
            list.Add(new RoleListItem(code, name));
        }

        return list;
    }

    public async Task<IReadOnlyList<string>> GetPermissionsForRoleAsync(string roleCode)
    {
        if (string.IsNullOrWhiteSpace(roleCode))
        {
            return Array.Empty<string>();
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT p.[Code]
            FROM RolePermissions rp
            INNER JOIN Permissions p ON p.[Code] = rp.PermissionCode
            WHERE rp.RoleCode = @Role
            ORDER BY p.[Code];
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Role", roleCode.Trim());
        var list = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (!reader.IsDBNull(0))
            {
                list.Add(reader.GetString(0));
            }
        }

        return list;
    }

    public async Task<PagedUsersResult> GetUsersPageAsync(int pageNumber, int pageSize)
    {
        pageNumber = Math.Max(1, pageNumber);
        pageSize = Math.Clamp(pageSize, 5, 100);
        var offset = (pageNumber - 1) * pageSize;

        if (IsPlatformActorWithoutOrgScope())
        {
            return new PagedUsersResult { TotalCount = 0, Items = [] };
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        var actorOrgId = GetActorOrgId();

        const string countSql = """
            SELECT COUNT(*) FROM Users
            WHERE [Role] <> N'BusinessAdmin'
              AND OrgId IS NOT NULL
              AND (@OrgId IS NULL OR OrgId = @OrgId);
            """;
        int totalCount;
        await using (var countCmd = new SqlCommand(countSql, connection))
        {
            countCmd.Parameters.Add("@OrgId", SqlDbType.Int).Value = actorOrgId ?? (object)DBNull.Value;
            totalCount = Convert.ToInt32(await countCmd.ExecuteScalarAsync());
        }

        const string pageSql = """
            SELECT
                Id,
                LTRIM(RTRIM(CONCAT(FirstName, N' ', LastName))) AS FullName,
                Email,
                [Role],
                IsActive,
                CreatedUtc
            FROM Users
            WHERE [Role] <> N'BusinessAdmin'
              AND OrgId IS NOT NULL
              AND (@OrgId IS NULL OR OrgId = @OrgId)
            ORDER BY CreatedUtc DESC, Id DESC
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;
            """;

        var items = new List<UserListItem>();
        await using var cmd = new SqlCommand(pageSql, connection);
        cmd.Parameters.AddWithValue("@Offset", offset);
        cmd.Parameters.AddWithValue("@PageSize", pageSize);
        cmd.Parameters.Add("@OrgId", SqlDbType.Int).Value = actorOrgId ?? (object)DBNull.Value;
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            items.Add(new UserListItem
            {
                Id = reader.GetInt32(0),
                Name = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                Email = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                Role = reader.IsDBNull(3) ? UserRoles.DefaultRoleCode : reader.GetString(3),
                IsActive = !reader.IsDBNull(4) && reader.GetBoolean(4),
                CreatedUtc = reader.IsDBNull(5) ? DateTime.UtcNow : reader.GetDateTime(5)
            });
        }

        return new PagedUsersResult { TotalCount = totalCount, Items = items };
    }

    public async Task<UserForAdminEdit?> GetUserProfileByIdAsync(int userId)
    {
        if (userId <= 0)
        {
            return null;
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string userSql = """
            SELECT Id, FirstName, LastName, Designation, Email, [Role], IsActive
            FROM Users
            WHERE Id = @Id;
            """;
        await using var userCmd = new SqlCommand(userSql, connection);
        userCmd.Parameters.AddWithValue("@Id", userId);
        await using var ur = await userCmd.ExecuteReaderAsync();
        if (!await ur.ReadAsync())
        {
            return null;
        }

        return new UserForAdminEdit
        {
            Id = ur.GetInt32(0),
            FirstName = ur.IsDBNull(1) ? string.Empty : ur.GetString(1),
            LastName = ur.IsDBNull(2) ? string.Empty : ur.GetString(2),
            Designation = ur.IsDBNull(3) ? string.Empty : ur.GetString(3),
            Email = ur.IsDBNull(4) ? string.Empty : ur.GetString(4),
            Role = ur.IsDBNull(5) ? UserRoles.DefaultRoleCode : ur.GetString(5),
            IsActive = !ur.IsDBNull(6) && ur.GetBoolean(6)
        };
    }

    public async Task<UserForAdminEdit?> GetUserForAdminEditAsync(int userId)
    {
        if (userId <= 0)
        {
            return null;
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string userSql = """
            SELECT Id, FirstName, LastName, Designation, Email, [Role], IsActive
            FROM Users
            WHERE Id = @Id
              AND [Role] <> N'BusinessAdmin'
              AND OrgId IS NOT NULL
              AND (@OrgId IS NULL OR OrgId = @OrgId);
            """;
        await using var userCmd = new SqlCommand(userSql, connection);
        userCmd.Parameters.AddWithValue("@Id", userId);
        userCmd.Parameters.Add("@OrgId", SqlDbType.Int).Value = GetActorOrgId() ?? (object)DBNull.Value;
        await using var ur = await userCmd.ExecuteReaderAsync();
        if (!await ur.ReadAsync())
        {
            return null;
        }

        var id = ur.GetInt32(0);
        var firstName = ur.IsDBNull(1) ? string.Empty : ur.GetString(1);
        var lastName = ur.IsDBNull(2) ? string.Empty : ur.GetString(2);
        var designation = ur.IsDBNull(3) ? string.Empty : ur.GetString(3);
        var emailVal = ur.IsDBNull(4) ? string.Empty : ur.GetString(4);
        var role = ur.IsDBNull(5) ? UserRoles.DefaultRoleCode : ur.GetString(5);
        var isActive = !ur.IsDBNull(6) && ur.GetBoolean(6);
        await ur.CloseAsync();

        return new UserForAdminEdit
        {
            Id = id,
            FirstName = firstName,
            LastName = lastName,
            Designation = designation,
            Email = emailVal,
            Role = role,
            IsActive = isActive
        };
    }

    public async Task UpdateUserAdminAsync(int userId, UserAdminEditInput input)
    {
        if (userId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(userId));
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);
        await using var tx = await connection.BeginTransactionAsync();

        var email = input.Email.Trim().ToLowerInvariant();
        const string emailDupSql = "SELECT COUNT(*) FROM Users WHERE Email = @Email AND Id <> @UserId;";
        await using (var dupCmd = new SqlCommand(emailDupSql, connection, (SqlTransaction)tx))
        {
            dupCmd.Parameters.AddWithValue("@Email", email);
            dupCmd.Parameters.AddWithValue("@UserId", userId);
            if (Convert.ToInt32(await dupCmd.ExecuteScalarAsync()) > 0)
            {
                throw new InvalidOperationException("Another account already uses this email.");
            }
        }

        var resolvedRole =
            await ResolveRoleFromDatabaseAsync(connection, (SqlTransaction)tx, input.Role);
        if (resolvedRole is null)
        {
            throw new InvalidOperationException("Unknown or invalid role.");
        }

        var actorId = (object?)GetActorUserId() ?? DBNull.Value;
        var newPasswordTrimmed = input.NewPassword?.Trim();
        var hasNewPassword = !string.IsNullOrEmpty(newPasswordTrimmed);

        if (hasNewPassword)
        {
            const string updateSql = """
                UPDATE Users
                SET FirstName = @FirstName,
                    LastName = @LastName,
                    Designation = @Designation,
                    Email = @Email,
                    PasswordHash = @PasswordHash,
                    [Role] = @Role,
                    IsActive = @IsActive,
                    UpdatedUtc = SYSUTCDATETIME(),
                    UpdatedBy = @UpdatedBy
                WHERE Id = @UserId;
                """;
            await using var up = new SqlCommand(updateSql, connection, (SqlTransaction)tx);
            up.Parameters.AddWithValue("@FirstName", input.FirstName.Trim());
            up.Parameters.AddWithValue("@LastName", input.LastName.Trim());
            up.Parameters.AddWithValue("@Designation", input.Designation.Trim());
            up.Parameters.AddWithValue("@Email", email);
            up.Parameters.AddWithValue("@PasswordHash", BCrypt.Net.BCrypt.HashPassword(newPasswordTrimmed!));
            up.Parameters.AddWithValue("@Role", resolvedRole);
            up.Parameters.AddWithValue("@IsActive", input.IsActive);
            up.Parameters.AddWithValue("@UpdatedBy", actorId);
            up.Parameters.AddWithValue("@UserId", userId);
            if (await up.ExecuteNonQueryAsync() != 1)
            {
                throw new InvalidOperationException("User was not found or could not be updated.");
            }
        }
        else
        {
            const string updateSql = """
                UPDATE Users
                SET FirstName = @FirstName,
                    LastName = @LastName,
                    Designation = @Designation,
                    Email = @Email,
                    [Role] = @Role,
                    IsActive = @IsActive,
                    UpdatedUtc = SYSUTCDATETIME(),
                    UpdatedBy = @UpdatedBy
                WHERE Id = @UserId;
                """;
            await using var up = new SqlCommand(updateSql, connection, (SqlTransaction)tx);
            up.Parameters.AddWithValue("@FirstName", input.FirstName.Trim());
            up.Parameters.AddWithValue("@LastName", input.LastName.Trim());
            up.Parameters.AddWithValue("@Designation", input.Designation.Trim());
            up.Parameters.AddWithValue("@Email", email);
            up.Parameters.AddWithValue("@Role", resolvedRole);
            up.Parameters.AddWithValue("@IsActive", input.IsActive);
            up.Parameters.AddWithValue("@UpdatedBy", actorId);
            up.Parameters.AddWithValue("@UserId", userId);
            if (await up.ExecuteNonQueryAsync() != 1)
            {
                throw new InvalidOperationException("User was not found or could not be updated.");
            }
        }

        await tx.CommitAsync();
    }

    public async Task<ProjectAccessPageData> GetProjectAccessPageDataAsync(int projectId)
    {
        if (projectId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(projectId));
        }

        var manageableProjects = await GetProjectLookupAsync();
        if (!manageableProjects.Any(p => p.Id == projectId))
        {
            throw new InvalidOperationException("You cannot manage access for this project.");
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string usersSql = """
            SELECT
                u.Id,
                LTRIM(RTRIM(CONCAT(u.FirstName, N' ', u.LastName))) AS FullName,
                u.Email
            FROM Users u
            INNER JOIN Projects p ON p.Id = @ProjectId
            WHERE u.IsActive = 1
              AND u.[Role] <> @AdminRole
              AND u.[Role] <> @BusinessAdminRole
              AND u.OrgId IS NOT NULL
              AND u.OrgId = p.OrgId
              AND u.Id <> p.LeadUserId
            ORDER BY u.FirstName, u.LastName, u.Id;
            """;

        var users = new List<LookupItem>();
        await using var usersCmd = new SqlCommand(usersSql, connection);
        usersCmd.Parameters.AddWithValue("@ProjectId", projectId);
        usersCmd.Parameters.AddWithValue("@AdminRole", UserRoles.Admin);
        usersCmd.Parameters.AddWithValue("@BusinessAdminRole", UserRoles.BusinessAdmin);
        await using var reader = await usersCmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var name = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
            var email = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
            var label = string.IsNullOrWhiteSpace(email) ? name : $"{name} ({email})";
            users.Add(new LookupItem
            {
                Id = reader.GetInt32(0),
                Label = label.Trim()
            });
        }

        return new ProjectAccessPageData
        {
            ManageableProjects = manageableProjects,
            Users = users
        };
    }

    public async Task<IReadOnlyList<int>> GetProjectAssignableTeamUserIdsAsync(int projectId)
    {
        var allTeamUserIds = await GetProjectTeamUserIdsAsync(projectId);
        if (allTeamUserIds.Count == 0)
        {
            return allTeamUserIds;
        }

        var assignableIds = (await GetProjectAccessPageDataAsync(projectId))
            .Users
            .Select(u => u.Id)
            .ToHashSet();

        return allTeamUserIds.Where(assignableIds.Contains).ToList();
    }

    private static async Task<IReadOnlyList<int>> GetProjectProtectedUserIdsAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        int projectId)
    {
        const string sql = """
            SELECT u.Id
            FROM Users u
            WHERE u.IsActive = 1
              AND (
                  u.[Role] = @AdminRole
                  OR u.Id = (SELECT p.LeadUserId FROM Projects p WHERE p.Id = @ProjectId)
              );
            """;

        await using var command = transaction is null
            ? new SqlCommand(sql, connection)
            : new SqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        command.Parameters.AddWithValue("@AdminRole", UserRoles.Admin);

        var protectedIds = new List<int>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            protectedIds.Add(reader.GetInt32(0));
        }

        return protectedIds;
    }

    public async Task<IReadOnlyList<int>> GetProjectTeamUserIdsAsync(int projectId)
    {
        if (projectId <= 0)
        {
            return Array.Empty<int>();
        }

        var manageableProjects = await GetProjectLookupAsync();
        if (!manageableProjects.Any(p => p.Id == projectId))
        {
            throw new InvalidOperationException("You cannot manage access for this project.");
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT UserId
            FROM UserProjectRights
            WHERE ProjectId = @ProjectId
            ORDER BY UserId;
            """;

        var userIds = new List<int>();
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            userIds.Add(reader.GetInt32(0));
        }

        return userIds;
    }

    public async Task UpdateProjectTeamAccessAsync(int projectId, IReadOnlyList<int> userIds)
    {
        if (projectId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(projectId));
        }

        var manageableProjects = await GetProjectLookupAsync();
        if (!manageableProjects.Any(p => p.Id == projectId))
        {
            throw new InvalidOperationException("You cannot manage access for this project.");
        }

        var selectedUserIds = (userIds ?? Array.Empty<int>())
            .Where(id => id > 0)
            .Distinct()
            .ToList();

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);
        await using var tx = await connection.BeginTransactionAsync();

        const string projectSql = "SELECT COUNT(*) FROM Projects WHERE Id = @ProjectId AND IsActive = 1;";
        await using (var projectCmd = new SqlCommand(projectSql, connection, (SqlTransaction)tx))
        {
            projectCmd.Parameters.AddWithValue("@ProjectId", projectId);
            if (Convert.ToInt32(await projectCmd.ExecuteScalarAsync()) != 1)
            {
                throw new InvalidOperationException("Project was not found or is inactive.");
            }
        }

        var protectedUserIds = (await GetProjectProtectedUserIdsAsync(connection, (SqlTransaction)tx, projectId))
            .ToHashSet();
        var assignableSelection = selectedUserIds.Where(id => !protectedUserIds.Contains(id)).ToList();

        if (assignableSelection.Count > 0)
        {
            var userParams = string.Join(",", assignableSelection.Select((_, i) => $"@User{i}"));
            var validUsersSql = $"""
                SELECT COUNT(*)
                FROM Users
                WHERE IsActive = 1
                  AND [Role] <> @AdminRole
                  AND Id <> (SELECT LeadUserId FROM Projects WHERE Id = @ProjectId)
                  AND Id IN ({userParams});
                """;
            await using var validUsersCmd = new SqlCommand(validUsersSql, connection, (SqlTransaction)tx);
            validUsersCmd.Parameters.AddWithValue("@ProjectId", projectId);
            validUsersCmd.Parameters.AddWithValue("@AdminRole", UserRoles.Admin);
            for (var i = 0; i < assignableSelection.Count; i++)
            {
                validUsersCmd.Parameters.AddWithValue($"@User{i}", assignableSelection[i]);
            }

            if (Convert.ToInt32(await validUsersCmd.ExecuteScalarAsync()) != assignableSelection.Count)
            {
                throw new InvalidOperationException("One or more selected users are invalid or cannot be assigned.");
            }
        }

        var finalUserIds = assignableSelection
            .Concat(protectedUserIds)
            .Distinct()
            .ToList();

        const string deleteSql = "DELETE FROM UserProjectRights WHERE ProjectId = @ProjectId;";
        await using (var deleteCmd = new SqlCommand(deleteSql, connection, (SqlTransaction)tx))
        {
            deleteCmd.Parameters.AddWithValue("@ProjectId", projectId);
            await deleteCmd.ExecuteNonQueryAsync();
        }

        if (finalUserIds.Count > 0)
        {
            const string insertSql = """
                INSERT INTO UserProjectRights (UserId, ProjectId, CreatedUtc, CreatedBy)
                SELECT u.Id, @ProjectId, SYSUTCDATETIME(), @ActorUserId
                FROM Users u
                WHERE u.Id = @UserId
                  AND u.IsActive = 1
                  AND NOT EXISTS (
                      SELECT 1
                      FROM UserProjectRights upr
                      WHERE upr.UserId = u.Id
                        AND upr.ProjectId = @ProjectId
                  );
                """;

            var actorId = (object?)GetActorUserId() ?? DBNull.Value;
            foreach (var userId in finalUserIds)
            {
                await using var insertCmd = new SqlCommand(insertSql, connection, (SqlTransaction)tx);
                insertCmd.Parameters.AddWithValue("@UserId", userId);
                insertCmd.Parameters.AddWithValue("@ProjectId", projectId);
                insertCmd.Parameters.AddWithValue("@ActorUserId", actorId);
                await insertCmd.ExecuteNonQueryAsync();
            }
        }

        await tx.CommitAsync();
    }

    public async Task<string?> GetUserDisplayNameByEmailAsync(string email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT LTRIM(RTRIM(CONCAT(FirstName, ' ', LastName)))
            FROM Users
            WHERE LOWER(Email) = LOWER(@Email) AND IsActive = 1;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Email", email.Trim());
        var result = await command.ExecuteScalarAsync();
        return result is string s && !string.IsNullOrWhiteSpace(s) ? s : null;
    }

    public async Task<IReadOnlyList<string>> SearchUserDisplayNamesAsync(string? query, int take)
    {
        if (take < 1)
        {
            take = 20;
        }

        if (take > 100)
        {
            take = 100;
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        var q = query?.Trim() ?? string.Empty;
        if (q.Length > 80)
        {
            q = q[..80];
        }

        // Empty @Q: return first N active users. Otherwise substring search on display name and email.
        const string sql = """
            SELECT TOP (@Take) LTRIM(RTRIM(CONCAT(FirstName, ' ', LastName))) AS DisplayName
            FROM Users
            WHERE IsActive = 1
              AND [Role] <> N'BusinessAdmin'
              AND OrgId IS NOT NULL
              AND (@OrgId IS NULL OR OrgId = @OrgId)
              AND (
                    @Q = N''
                 OR CHARINDEX(LOWER(@Q), LOWER(LTRIM(RTRIM(CONCAT(FirstName, N' ', LastName))))) > 0
                 OR CHARINDEX(LOWER(@Q), LOWER(Email)) > 0
              )
            ORDER BY FirstName, LastName;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Take", take);
        command.Parameters.AddWithValue("@Q", q);
        command.Parameters.Add("@OrgId", SqlDbType.Int).Value = GetActorOrgId() ?? (object)DBNull.Value;

        var list = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (!reader.IsDBNull(0))
            {
                var name = reader.GetString(0);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    list.Add(name);
                }
            }
        }

        return list;
    }

    public async Task<IReadOnlyList<string>> SearchProjectAssignableUserDisplayNamesAsync(int projectId, string? query, int take)
    {
        if (projectId <= 0)
        {
            return [];
        }

        if (take < 1)
        {
            take = 20;
        }

        if (take > 100)
        {
            take = 100;
        }

        var assignableIds = await GetProjectAssignableTeamUserIdsAsync(projectId);
        if (assignableIds.Count == 0)
        {
            return [];
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        var q = query?.Trim() ?? string.Empty;
        if (q.Length > 80)
        {
            q = q[..80];
        }

        var idList = string.Join(',', assignableIds);
        var sql = $"""
            SELECT TOP (@Take) LTRIM(RTRIM(CONCAT(FirstName, N' ', LastName))) AS DisplayName
            FROM Users
            WHERE IsActive = 1
              AND Id IN ({idList})
              AND (
                    @Q = N''
                 OR CHARINDEX(LOWER(@Q), LOWER(LTRIM(RTRIM(CONCAT(FirstName, N' ', LastName))))) > 0
                 OR CHARINDEX(LOWER(@Q), LOWER(Email)) > 0
              )
            ORDER BY FirstName, LastName;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Take", take);
        command.Parameters.AddWithValue("@Q", q);

        var list = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (!reader.IsDBNull(0))
            {
                var name = reader.GetString(0);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    list.Add(name);
                }
            }
        }

        return list;
    }

    public async Task<IReadOnlyList<LookupItem>> SearchUsersForMentionsAsync(string? query, int take)
    {
        if (take < 1)
        {
            take = 20;
        }

        if (take > 100)
        {
            take = 100;
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        var q = query?.Trim() ?? string.Empty;
        if (q.Length > 80)
        {
            q = q[..80];
        }

        const string sql = """
            SELECT TOP (@Take)
                u.Id,
                LTRIM(RTRIM(CONCAT(u.FirstName, N' ', u.LastName))) AS DisplayName
            FROM Users u
            WHERE u.IsActive = 1
              AND u.[Role] <> N'BusinessAdmin'
              AND u.OrgId IS NOT NULL
              AND (@OrgId IS NULL OR u.OrgId = @OrgId)
              AND (
                    @Q = N''
                 OR CHARINDEX(LOWER(@Q), LOWER(LTRIM(RTRIM(CONCAT(u.FirstName, N' ', u.LastName))))) > 0
                 OR CHARINDEX(LOWER(@Q), LOWER(u.Email)) > 0
              )
            ORDER BY u.FirstName, u.LastName;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Take", take);
        command.Parameters.AddWithValue("@Q", q);
        command.Parameters.Add("@OrgId", SqlDbType.Int).Value = GetActorOrgId() ?? (object)DBNull.Value;

        var list = new List<LookupItem>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (!reader.IsDBNull(0) && !reader.IsDBNull(1))
            {
                var id = reader.GetInt32(0);
                var name = reader.GetString(1);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    list.Add(new LookupItem { Id = id, Label = name });
                }
            }
        }

        return list;
    }

    public async Task<Guid> CreateUserSessionAsync(int userId, string refreshTokenHash, string? userAgent, string? ip)
    {
        var id = Guid.NewGuid();
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        var by = (object?)GetActorUserId() ?? (object)userId;

        const string sql = """
            INSERT INTO UserSessions (Id, UserId, RefreshTokenHash, LastActivityUtc, CreatedUtc, UpdatedUtc, UserAgent, IpAddress, CreatedBy, UpdatedBy)
            VALUES (@Id, @UserId, @Hash, SYSUTCDATETIME(), SYSUTCDATETIME(), NULL, @UserAgent, @Ip, @By, NULL);
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Id", id);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@Hash", refreshTokenHash);
        command.Parameters.AddWithValue("@UserAgent", (object?)userAgent ?? DBNull.Value);
        command.Parameters.AddWithValue("@Ip", (object?)ip ?? DBNull.Value);
        command.Parameters.AddWithValue("@By", by);
        await command.ExecuteNonQueryAsync();
        return id;
    }

    public async Task<UserSessionRow?> GetUserSessionAsync(Guid id)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT Id, UserId, RefreshTokenHash, LastActivityUtc, RevokedUtc
            FROM UserSessions
            WHERE Id = @Id;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Id", id);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new UserSessionRow
        {
            Id = reader.GetGuid(0),
            UserId = reader.GetInt32(1),
            RefreshTokenHash = reader.GetString(2),
            LastActivityUtc = reader.GetDateTime(3),
            RevokedUtc = reader.IsDBNull(4) ? null : reader.GetDateTime(4)
        };
    }

    public async Task UpdateSessionLastActivityOnlyAsync(Guid id, DateTime lastActivityUtc)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);
        var by = (object?)GetActorUserId() ?? DBNull.Value;

        const string sql = """
            UPDATE UserSessions
            SET LastActivityUtc = @Last, UpdatedUtc = SYSUTCDATETIME(), UpdatedBy = @UpdatedBy
            WHERE Id = @Id
              AND RevokedUtc IS NULL
              AND LastActivityUtc <> @Last;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Id", id);
        command.Parameters.AddWithValue("@Last", lastActivityUtc);
        command.Parameters.AddWithValue("@UpdatedBy", by);
        await command.ExecuteNonQueryAsync();
    }

    public async Task UpdateSessionRefreshAndActivityAsync(Guid id, string newRefreshTokenHash, DateTime lastActivityUtc)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);
        var by = (object?)GetActorUserId() ?? DBNull.Value;

        const string sql = """
            UPDATE UserSessions
            SET RefreshTokenHash = @Hash, LastActivityUtc = @Last, UpdatedUtc = SYSUTCDATETIME(), UpdatedBy = @UpdatedBy
            WHERE Id = @Id
              AND RevokedUtc IS NULL
              AND (
                    RefreshTokenHash <> @Hash
                 OR LastActivityUtc <> @Last
              );
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Id", id);
        command.Parameters.AddWithValue("@Hash", newRefreshTokenHash);
        command.Parameters.AddWithValue("@Last", lastActivityUtc);
        command.Parameters.AddWithValue("@UpdatedBy", by);
        await command.ExecuteNonQueryAsync();
    }

    public async Task RevokeUserSessionAsync(Guid id)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);
        var by = (object?)GetActorUserId() ?? DBNull.Value;

        const string sql = """
            UPDATE UserSessions
            SET RevokedUtc = SYSUTCDATETIME(), UpdatedUtc = SYSUTCDATETIME(), UpdatedBy = @UpdatedBy
            WHERE Id = @Id AND RevokedUtc IS NULL;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Id", id);
        command.Parameters.AddWithValue("@UpdatedBy", by);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<IssueDetails?> GetIssueAsync(int issueId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string issueSql = """
            SELECT i.Id, i.IssueKey, i.ProjectId, p.[Key], p.[Name], i.Title, i.Summary, i.[Description],
                   i.IssueType, i.Priority, i.Status,
                   CONCAT(ua.FirstName, ' ', ua.LastName) AS AssigneeName,
                   CONCAT(ur.FirstName, ' ', ur.LastName) AS ReporterName,
                   i.StoryPoints, i.StartDate, i.EndDate, i.CreatedUtc, ISNULL(i.UpdatedUtc, i.CreatedUtc), p.DeliveryModel,
                   pl.ParentIssueId, parent.IssueKey, parent.Title, parent.IssueType, parent.StartDate, parent.EndDate
            FROM Issues i
            INNER JOIN Projects p ON p.Id = i.ProjectId
            INNER JOIN Users ua ON ua.Id = i.AssigneeUserId
            INNER JOIN Users ur ON ur.Id = i.ReporterUserId
            LEFT JOIN IssueParentLinks pl ON pl.ChildIssueId = i.Id
            LEFT JOIN Issues parent ON parent.Id = pl.ParentIssueId
            WHERE i.Id = @Id;
            """;

        await using var issueCommand = new SqlCommand(issueSql, connection);
        issueCommand.Parameters.AddWithValue("@Id", issueId);

        await using var reader = await issueCommand.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        var issue = new IssueDetails
        {
            Id = reader.GetInt32(0),
            IssueKey = reader.GetString(1),
            ProjectId = reader.GetInt32(2),
            ProjectKey = reader.GetString(3),
            ProjectName = reader.GetString(4),
            Title = reader.GetString(5),
            Summary = reader.GetString(6),
            Description = reader.GetString(7),
            IssueType = reader.GetString(8),
            Priority = reader.GetString(9),
            Status = reader.GetString(10),
            Assignee = reader.GetString(11),
            Reporter = reader.GetString(12),
            StoryPoints = reader.IsDBNull(13) ? null : reader.GetInt32(13),
            StartDate = reader.IsDBNull(14) ? null : reader.GetDateTime(14),
            EndDate = reader.IsDBNull(15) ? null : reader.GetDateTime(15),
            CreatedUtc = reader.GetDateTime(16),
            UpdatedUtc = reader.GetDateTime(17),
            ProjectDeliveryModel = reader.GetString(18),
            ParentIssueId = reader.IsDBNull(19) ? null : reader.GetInt32(19),
            ParentIssueKey = reader.IsDBNull(20) ? null : reader.GetString(20),
            ParentTitle = reader.IsDBNull(21) ? null : reader.GetString(21),
            ParentIssueType = reader.IsDBNull(22) ? null : reader.GetString(22),
            ParentStartDate = reader.IsDBNull(23) ? null : reader.GetDateTime(23),
            ParentEndDate = reader.IsDBNull(24) ? null : reader.GetDateTime(24)
        };

        await reader.CloseAsync();

        const string childSql = """
            SELECT i.Id, i.IssueKey, i.Title, i.IssueType
            FROM IssueParentLinks l
            INNER JOIN Issues i ON i.Id = l.ChildIssueId
            WHERE l.ParentIssueId = @Id
            ORDER BY i.IssueKey;
            """;

        await using (var childCmd = new SqlCommand(childSql, connection))
        {
            childCmd.Parameters.AddWithValue("@Id", issueId);
            await using var ch = await childCmd.ExecuteReaderAsync();
            while (await ch.ReadAsync())
            {
                issue.ChildIssues.Add(new LinkedIssueRef
                {
                    Id = ch.GetInt32(0),
                    IssueKey = ch.GetString(1),
                    Title = ch.GetString(2),
                    IssueType = ch.GetString(3)
                });
            }
        }

        const string commentSql = """
            SELECT c.Id, CONCAT(u.FirstName, ' ', u.LastName) AS AuthorName, c.Body, c.CreatedUtc
            FROM Comments c
            INNER JOIN Users u ON u.Id = c.AuthorUserId
            WHERE c.IssueId = @IssueId
            ORDER BY c.CreatedUtc DESC;
            """;

        await using (var commentCommand = new SqlCommand(commentSql, connection))
        {
            commentCommand.Parameters.AddWithValue("@IssueId", issueId);
            await using var commentReader = await commentCommand.ExecuteReaderAsync();
            while (await commentReader.ReadAsync())
            {
                issue.Comments.Add(new IssueComment
                {
                    Id = commentReader.GetInt32(0),
                    Author = commentReader.GetString(1),
                    Body = commentReader.GetString(2),
                    CreatedUtc = commentReader.GetDateTime(3)
                });
            }
        }

        const string attachmentSql = """
            SELECT
                a.Id,
                a.FileName,
                a.ContentType,
                a.FileSizeBytes,
                a.CreatedUtc,
                CONCAT(u.FirstName, ' ', u.LastName) AS UploadedBy
            FROM IssueAttachments a
            INNER JOIN Users u ON u.Id = a.UploadedByUserId
            WHERE a.IssueId = @IssueId
            ORDER BY a.CreatedUtc DESC, a.Id DESC;
            """;
        await using var attachmentCmd = new SqlCommand(attachmentSql, connection);
        attachmentCmd.Parameters.AddWithValue("@IssueId", issueId);
        await using var attachmentReader = await attachmentCmd.ExecuteReaderAsync();
        while (await attachmentReader.ReadAsync())
        {
            issue.Attachments.Add(new IssueAttachmentSummary
            {
                Id = attachmentReader.GetInt32(0),
                FileName = attachmentReader.IsDBNull(1) ? "attachment" : attachmentReader.GetString(1),
                ContentType = attachmentReader.IsDBNull(2) ? "application/octet-stream" : attachmentReader.GetString(2),
                FileSizeBytes = attachmentReader.IsDBNull(3) ? 0 : attachmentReader.GetInt64(3),
                CreatedUtc = attachmentReader.IsDBNull(4) ? DateTime.UtcNow : attachmentReader.GetDateTime(4),
                UploadedBy = attachmentReader.IsDBNull(5) ? string.Empty : attachmentReader.GetString(5)
            });
        }

        return issue;
    }

    public async Task<IReadOnlyList<LookupItem>> GetProjectLookupAsync()
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        var actorUserId = GetActorUserId();
        var actorOrgId = GetActorOrgId();

        const string sql = """
            SELECT Id, CONCAT([Key], ' - ', [Name])
            FROM Projects
            WHERE (@OrgId IS NULL OR OrgId = @OrgId)
              AND (@ActorUserId IS NULL OR EXISTS (
                    SELECT 1
                    FROM UserProjectRights upr
                    WHERE upr.ProjectId = Projects.Id
                      AND upr.UserId = @ActorUserId
            ))
            ORDER BY [Name];
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@ActorUserId", SqlDbType.Int).Value = actorUserId ?? (object)DBNull.Value;
        command.Parameters.Add("@OrgId", SqlDbType.Int).Value = actorOrgId ?? (object)DBNull.Value;
        await using var reader = await command.ExecuteReaderAsync();
        var items = new List<LookupItem>();
        while (await reader.ReadAsync())
        {
            items.Add(new LookupItem
            {
                Id = reader.GetInt32(0),
                Label = reader.GetString(1)
            });
        }

        return items;
    }

    public async Task<string?> GetProjectDeliveryModelAsync(int projectId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = "SELECT DeliveryModel FROM Projects WHERE Id = @Id;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Id", projectId);
        var result = await command.ExecuteScalarAsync();
        if (result is null or DBNull)
        {
            return null;
        }

        return Convert.ToString(result);
    }

    public async Task<int> GetInProgressIssueCountForAssigneeAsync(int projectId, string assigneeDisplayName, int? excludeIssueId = null)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT COUNT(*)
            FROM Issues i
            INNER JOIN Users u ON u.Id = i.AssigneeUserId
            WHERE i.ProjectId = @ProjectId
              AND i.Status = @Status
              AND CONCAT(u.FirstName, N' ', u.LastName) = @Assignee
              AND (@ExcludeIssueId IS NULL OR i.Id <> @ExcludeIssueId);
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        command.Parameters.AddWithValue("@Status", IssueStatusExtensions.InProgress);
        command.Parameters.AddWithValue("@Assignee", assigneeDisplayName);
        command.Parameters.Add("@ExcludeIssueId", SqlDbType.Int).Value = excludeIssueId ?? (object)DBNull.Value;

        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    public async Task<IReadOnlyList<LookupItem>> GetIssuesForParentLinkAsync(int projectId, string requiredParentIssueType)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT i.Id, CONCAT(i.IssueKey, N' — ', i.Title) AS Lbl, i.StartDate, i.EndDate
            FROM Issues i
            WHERE i.ProjectId = @ProjectId AND i.IssueType = @Type
            ORDER BY i.IssueKey;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        command.Parameters.AddWithValue("@Type", requiredParentIssueType);
        var list = new List<LookupItem>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(new LookupItem
            {
                Id = reader.GetInt32(0),
                Label = reader.GetString(1),
                StartDate = reader.IsDBNull(2) ? null : reader.GetDateTime(2),
                EndDate = reader.IsDBNull(3) ? null : reader.GetDateTime(3)
            });
        }

        return list;
    }

    public async Task<string?> GetParentLinkValidationErrorAsync(int projectId, int? parentIssueId, string newIssueType, DateTime? childStartDate, DateTime? childEndDate)
    {
        if (string.Equals(newIssueType, IssueTypeExtensions.Epic, StringComparison.Ordinal))
        {
            return parentIssueId is > 0
                ? "Epics are top-level work. Remove the parent link."
                : null;
        }

        if (string.Equals(newIssueType, IssueTypeExtensions.Story, StringComparison.Ordinal))
        {
            if (parentIssueId is null or <= 0)
            {
                return "Select the epic this user story belongs to.";
            }

            var parentErr = await VerifyParentIssueTypeAsync(projectId, parentIssueId.Value, IssueTypeExtensions.Epic, "The parent must be an epic in the same project.");
            if (parentErr is not null)
            {
                return parentErr;
            }

            return await ValidateChildDateRangeAgainstParentAsync(parentIssueId.Value, childStartDate, childEndDate);
        }

        if (string.Equals(newIssueType, IssueTypeExtensions.Task, StringComparison.Ordinal) ||
            string.Equals(newIssueType, IssueTypeExtensions.Bug, StringComparison.Ordinal))
        {
            if (parentIssueId is null or <= 0)
            {
                return "Select a user story to link this work item to.";
            }

            var parentErr = await VerifyParentIssueTypeAsync(
                projectId,
                parentIssueId.Value,
                IssueTypeExtensions.Story,
                "The parent must be a user story in the same project.");
            if (parentErr is not null)
            {
                return parentErr;
            }

            return await ValidateChildDateRangeAgainstParentAsync(parentIssueId.Value, childStartDate, childEndDate);
        }

        return null;
    }

    public async Task<int> CreateIssueAsync(IssueCreateInput input)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();

        try
        {
            var projectKey = await GetProjectKeyAsync(connection, transaction, input.ProjectId);
            var nextNumber = await GetNextIssueNumberAsync(connection, transaction, input.ProjectId);
            var reporterUserId = await ResolveAuthenticatedUserIdAsync(connection, transaction)
                ?? throw new InvalidOperationException("Could not resolve your account. Sign out and sign in again.");
            var assigneeUserId = await ResolveProjectAssigneeUserIdAsync(connection, transaction, input.ProjectId, input.Assignee.Trim());
            var actor = await ResolveActorUserIdAsync(connection, transaction, reporterUserId);
            var by = (object)actor;

            const string insertSql = """
                INSERT INTO Issues
                (ProjectId, IssueKey, Title, Summary, [Description], IssueType, Priority, Status, AssigneeUserId, ReporterUserId, StoryPoints, StartDate, EndDate, CreatedUtc, UpdatedUtc, CreatedBy, UpdatedBy)
                VALUES
                (@ProjectId, @IssueKey, @Title, @Summary, @Description, @IssueType, @Priority, @Status, @AssigneeUserId, @ReporterUserId, @StoryPoints, @StartDate, @EndDate, SYSUTCDATETIME(), NULL, @By, NULL);
                SELECT CAST(SCOPE_IDENTITY() AS INT);
                """;

            await using var command = new SqlCommand(insertSql, connection, transaction);
            command.Parameters.AddWithValue("@ProjectId", input.ProjectId);
            command.Parameters.AddWithValue("@IssueKey", $"{projectKey}-{nextNumber}");
            command.Parameters.AddWithValue("@Title", input.Title);
            command.Parameters.AddWithValue("@Summary", input.Summary);
            command.Parameters.AddWithValue("@Description", input.Description);
            command.Parameters.AddWithValue("@IssueType", input.IssueType);
            command.Parameters.AddWithValue("@Priority", input.Priority);
            command.Parameters.AddWithValue("@Status", input.Status);
            command.Parameters.AddWithValue("@AssigneeUserId", assigneeUserId);
            command.Parameters.AddWithValue("@ReporterUserId", reporterUserId);
            command.Parameters.AddWithValue("@By", by);
            command.Parameters.Add("@StoryPoints", SqlDbType.Int).Value = input.StoryPoints ?? (object)DBNull.Value;
            command.Parameters.Add("@StartDate", SqlDbType.Date).Value = input.StartDate?.Date ?? (object)DBNull.Value;
            command.Parameters.Add("@EndDate", SqlDbType.Date).Value = input.EndDate?.Date ?? (object)DBNull.Value;

            var issueId = Convert.ToInt32(await command.ExecuteScalarAsync());
            if (!string.Equals(input.IssueType, IssueTypeExtensions.Epic, StringComparison.Ordinal) &&
                input.ParentIssueId is { } parentId and > 0)
            {
                const string linkSql = """
                    INSERT INTO IssueParentLinks (ChildIssueId, ParentIssueId, CreatedUtc, UpdatedUtc, CreatedBy, UpdatedBy)
                    VALUES (@Child, @Parent, SYSUTCDATETIME(), NULL, @By, NULL);
                    """;
                await using var linkCmd = new SqlCommand(linkSql, connection, transaction);
                linkCmd.Parameters.AddWithValue("@Child", issueId);
                linkCmd.Parameters.AddWithValue("@Parent", parentId);
                linkCmd.Parameters.AddWithValue("@By", by);
                await linkCmd.ExecuteNonQueryAsync();
            }

            await SyncIssueDescriptionMentionsAsync(connection, transaction, issueId, input.Description, input.MentionedUserIdsCsv, actor);

            await transaction.CommitAsync();
            return issueId;
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task UpdateIssueStatusAsync(int issueId, string status)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);
        var by = (object?)GetActorUserId() ?? DBNull.Value;

        const string sql = """
            UPDATE Issues
            SET Status = @Status, UpdatedUtc = SYSUTCDATETIME(), UpdatedBy = @UpdatedBy
            WHERE Id = @Id AND ISNULL(Status, N'') <> ISNULL(@Status, N'');
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Status", status);
        command.Parameters.AddWithValue("@UpdatedBy", by);
        command.Parameters.AddWithValue("@Id", issueId);
        await command.ExecuteNonQueryAsync();
    }

    public async Task UpdateIssueAsync(int issueId, IssueEditInput input)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();

        try
        {
            var projectId = await GetIssueProjectIdAsync(connection, transaction, issueId)
                ?? throw new InvalidOperationException("Work item was not found.");
            var assigneeUserId = await ResolveProjectAssigneeUserIdAsync(connection, transaction, projectId, input.Assignee.Trim());
            var actorFallback = await ResolveAuthenticatedUserIdAsync(connection, transaction) ?? assigneeUserId;
            var actorUserId = await ResolveActorUserIdAsync(connection, transaction, actorFallback);
            var by = (object)actorUserId;
            var parentIssueId = await GetParentIssueIdForChildAsync(connection, transaction, issueId);
            if (parentIssueId.HasValue)
            {
                var parentDateErr = await ValidateChildDateRangeAgainstParentAsync(parentIssueId.Value, input.StartDate, input.EndDate);
                if (parentDateErr is not null)
                {
                    throw new InvalidOperationException(parentDateErr);
                }
            }

            const string sql = """
                UPDATE Issues
                SET Title = @Title,
                    Summary = @Summary,
                    [Description] = @Description,
                    IssueType = @IssueType,
                    Priority = @Priority,
                    Status = @Status,
                    AssigneeUserId = @AssigneeUserId,
                    StoryPoints = @StoryPoints,
                    StartDate = @StartDate,
                    EndDate = @EndDate,
                    UpdatedUtc = SYSUTCDATETIME(),
                    UpdatedBy = @UpdatedBy
                WHERE Id = @Id
                  AND (
                        ISNULL(Title, N'') <> ISNULL(@Title, N'')
                     OR ISNULL(Summary, N'') <> ISNULL(@Summary, N'')
                     OR ISNULL([Description], N'') <> ISNULL(@Description, N'')
                     OR ISNULL(IssueType, N'') <> ISNULL(@IssueType, N'')
                     OR ISNULL(Priority, N'') <> ISNULL(@Priority, N'')
                     OR ISNULL(Status, N'') <> ISNULL(@Status, N'')
                     OR ISNULL(AssigneeUserId, -1) <> ISNULL(@AssigneeUserId, -1)
                     OR ISNULL(StoryPoints, -2147483648) <> ISNULL(@StoryPoints, -2147483648)
                     OR ISNULL(StartDate, CONVERT(date, '0001-01-01')) <> ISNULL(@StartDate, CONVERT(date, '0001-01-01'))
                     OR ISNULL(EndDate, CONVERT(date, '0001-01-01')) <> ISNULL(@EndDate, CONVERT(date, '0001-01-01'))
                  );
                """;

            await using var command = new SqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("@Title", input.Title);
            command.Parameters.AddWithValue("@Summary", input.Summary);
            command.Parameters.AddWithValue("@Description", input.Description);
            command.Parameters.AddWithValue("@IssueType", input.IssueType);
            command.Parameters.AddWithValue("@Priority", input.Priority);
            command.Parameters.AddWithValue("@Status", input.Status);
            command.Parameters.AddWithValue("@AssigneeUserId", assigneeUserId);
            command.Parameters.AddWithValue("@UpdatedBy", by);
            command.Parameters.Add("@StoryPoints", SqlDbType.Int).Value = input.StoryPoints ?? (object)DBNull.Value;
            command.Parameters.Add("@StartDate", SqlDbType.Date).Value = input.StartDate?.Date ?? (object)DBNull.Value;
            command.Parameters.Add("@EndDate", SqlDbType.Date).Value = input.EndDate?.Date ?? (object)DBNull.Value;
            command.Parameters.AddWithValue("@Id", issueId);
            await command.ExecuteNonQueryAsync();

            await SyncIssueDescriptionMentionsAsync(connection, transaction, issueId, input.Description, input.MentionedUserIdsCsv, actorUserId);

            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task AddCommentAsync(int issueId, CommentInput input)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();

        try
        {
            var authorUserId = await ResolveUserIdByDisplayNameAsync(connection, transaction, input.Author.Trim(), "comment author");
            var cBy = (object)authorUserId;

            const string insertSql = """
                INSERT INTO Comments (IssueId, AuthorUserId, Body, CreatedUtc, UpdatedUtc, CreatedBy, UpdatedBy)
                VALUES (@IssueId, @AuthorUserId, @Body, SYSUTCDATETIME(), NULL, @CBy, NULL);
                SELECT CAST(SCOPE_IDENTITY() AS INT);
                """;

            await using var insertCommand = new SqlCommand(insertSql, connection, transaction);
            insertCommand.Parameters.AddWithValue("@IssueId", issueId);
            insertCommand.Parameters.AddWithValue("@AuthorUserId", authorUserId);
            insertCommand.Parameters.AddWithValue("@Body", input.Body);
            insertCommand.Parameters.AddWithValue("@CBy", cBy);
            var commentId = Convert.ToInt32(await insertCommand.ExecuteScalarAsync());

            const string touchIssueSql = """
                UPDATE Issues
                SET UpdatedUtc = SYSUTCDATETIME(), UpdatedBy = @IBy
                WHERE Id = @IssueId;
                """;
            await using var touchIssueCommand = new SqlCommand(touchIssueSql, connection, transaction);
            var iBy = (object?)GetActorUserId() ?? cBy;
            touchIssueCommand.Parameters.AddWithValue("@IBy", iBy);
            touchIssueCommand.Parameters.AddWithValue("@IssueId", issueId);
            await touchIssueCommand.ExecuteNonQueryAsync();

            await CreateCommentMentionNotificationsAsync(connection, transaction, issueId, commentId, input.Body, input.MentionedUserIdsCsv, authorUserId);

            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task<int> AddIssueAttachmentAsync(int issueId, string fileName, string contentType, byte[] content)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync();

        try
        {
            var actorUserId = GetActorUserId();
            if (actorUserId is null)
            {
                throw new InvalidOperationException("You must be signed in to upload attachments.");
            }

            const string issueExistsSql = "SELECT COUNT(*) FROM Issues WHERE Id = @IssueId;";
            await using (var existsCmd = new SqlCommand(issueExistsSql, connection, tx))
            {
                existsCmd.Parameters.AddWithValue("@IssueId", issueId);
                if (Convert.ToInt32(await existsCmd.ExecuteScalarAsync()) == 0)
                {
                    throw new InvalidOperationException("Issue not found.");
                }
            }

            const string insertSql = """
                INSERT INTO IssueAttachments
                (
                    IssueId, FileName, ContentType, FileSizeBytes, Content,
                    UploadedByUserId, CreatedUtc, UpdatedUtc, CreatedBy, UpdatedBy
                )
                VALUES
                (
                    @IssueId, @FileName, @ContentType, @FileSizeBytes, @Content,
                    @UploadedByUserId, SYSUTCDATETIME(), NULL, @CreatedBy, NULL
                );
                SELECT CAST(SCOPE_IDENTITY() AS INT);
                """;
            await using var insert = new SqlCommand(insertSql, connection, tx);
            insert.Parameters.AddWithValue("@IssueId", issueId);
            insert.Parameters.AddWithValue("@FileName", fileName);
            insert.Parameters.AddWithValue("@ContentType", contentType);
            insert.Parameters.AddWithValue("@FileSizeBytes", (long)content.LongLength);
            insert.Parameters.Add("@Content", SqlDbType.VarBinary, -1).Value = content;
            insert.Parameters.AddWithValue("@UploadedByUserId", actorUserId.Value);
            insert.Parameters.AddWithValue("@CreatedBy", actorUserId.Value);
            var attachmentId = Convert.ToInt32(await insert.ExecuteScalarAsync());

            const string touchIssueSql = """
                UPDATE Issues
                SET UpdatedUtc = SYSUTCDATETIME(), UpdatedBy = @UpdatedBy
                WHERE Id = @IssueId;
                """;
            await using var touch = new SqlCommand(touchIssueSql, connection, tx);
            touch.Parameters.AddWithValue("@UpdatedBy", actorUserId.Value);
            touch.Parameters.AddWithValue("@IssueId", issueId);
            await touch.ExecuteNonQueryAsync();

            await tx.CommitAsync();
            return attachmentId;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task<IssueAttachmentDownload?> GetIssueAttachmentAsync(int attachmentId)
    {
        if (attachmentId <= 0)
        {
            return null;
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT Id, IssueId, FileName, ContentType, Content
            FROM IssueAttachments
            WHERE Id = @Id;
            """;
        await using var cmd = new SqlCommand(sql, connection);
        cmd.Parameters.AddWithValue("@Id", attachmentId);
        await using var reader = await cmd.ExecuteReaderAsync(CommandBehavior.SequentialAccess);
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new IssueAttachmentDownload
        {
            Id = reader.GetInt32(0),
            IssueId = reader.GetInt32(1),
            FileName = reader.IsDBNull(2) ? "attachment" : reader.GetString(2),
            ContentType = reader.IsDBNull(3) ? "application/octet-stream" : reader.GetString(3),
            Content = reader.IsDBNull(4) ? [] : (byte[])reader[4]
        };
    }

    public async Task<int> GetUnreadNotificationCountAsync(int userId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        const string sql = "SELECT COUNT(*) FROM Notifications WHERE UserId = @UserId AND IsRead = 0;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@UserId", userId);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    public async Task<IReadOnlyList<UserNotification>> GetNotificationsAsync(int userId, int take)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT TOP (@Take)
                n.Id,
                n.Title,
                n.Body,
                n.Url,
                i.IssueKey,
                p.[Key] AS ProjectKey,
                n.IsRead,
                n.CreatedUtc
            FROM Notifications n
            OUTER APPLY
            (
                SELECT CASE
                    WHEN n.Url LIKE '/Issues/Details/%'
                        THEN TRY_CONVERT(INT, RIGHT(n.Url, CHARINDEX('/', REVERSE(n.Url)) - 1))
                    WHEN n.Url LIKE '/Issues/Details?id=%'
                        THEN TRY_CONVERT(INT, SUBSTRING(n.Url, LEN('/Issues/Details?id=') + 1, 32))
                    ELSE NULL
                END AS IssueId
            ) parsed
            LEFT JOIN Issues i ON i.Id = parsed.IssueId
            LEFT JOIN Projects p ON p.Id = i.ProjectId
            WHERE n.UserId = @UserId
            ORDER BY n.CreatedUtc DESC, n.Id DESC;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@Take", take <= 0 ? 20 : Math.Min(take, 200));

        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<UserNotification>();
        while (await reader.ReadAsync())
        {
            result.Add(new UserNotification
            {
                Id = reader.GetInt32(0),
                Title = reader.GetString(1),
                Body = reader.GetString(2),
                Url = reader.GetString(3),
                IssueKey = reader.IsDBNull(4) ? null : reader.GetString(4),
                ProjectKey = reader.IsDBNull(5) ? null : reader.GetString(5),
                IsRead = reader.GetBoolean(6),
                CreatedUtc = reader.GetDateTime(7)
            });
        }

        return result;
    }

    public async Task MarkAllNotificationsReadAsync(int userId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string sql = """
            UPDATE Notifications
            SET IsRead = 1,
                ReadUtc = SYSUTCDATETIME(),
                UpdatedUtc = SYSUTCDATETIME(),
                UpdatedBy = @UpdatedBy
            WHERE UserId = @UserId
              AND IsRead = 0;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@UpdatedBy", (object?)GetActorUserId() ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
    }

    public async Task MarkNotificationReadAsync(int userId, int notificationId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string sql = """
            UPDATE Notifications
            SET IsRead = 1,
                ReadUtc = SYSUTCDATETIME(),
                UpdatedUtc = SYSUTCDATETIME(),
                UpdatedBy = @UpdatedBy
            WHERE Id = @NotificationId
              AND UserId = @UserId
              AND IsRead = 0;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@NotificationId", notificationId);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@UpdatedBy", (object?)GetActorUserId() ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
    }

    public async Task UpsertPushSubscriptionAsync(int userId, string endpoint, string p256dh, string auth)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string sql = """
            IF EXISTS (
                SELECT 1
                FROM PushSubscriptions
                WHERE UserId = @UserId
                  AND EndpointHash = HASHBYTES('SHA2_256', @Endpoint)
            )
            BEGIN
                UPDATE PushSubscriptions
                SET Endpoint = @Endpoint,
                    P256dh = @P256dh,
                    Auth = @Auth,
                    UpdatedUtc = SYSUTCDATETIME(),
                    UpdatedBy = @UpdatedBy
                WHERE UserId = @UserId
                  AND EndpointHash = HASHBYTES('SHA2_256', @Endpoint);
            END
            ELSE
            BEGIN
                INSERT INTO PushSubscriptions
                (UserId, Endpoint, EndpointHash, P256dh, Auth, CreatedUtc, UpdatedUtc, CreatedBy, UpdatedBy)
                VALUES
                (@UserId, @Endpoint, HASHBYTES('SHA2_256', @Endpoint), @P256dh, @Auth, SYSUTCDATETIME(), NULL, @UpdatedBy, NULL);
            END;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@Endpoint", endpoint);
        command.Parameters.AddWithValue("@P256dh", p256dh);
        command.Parameters.AddWithValue("@Auth", auth);
        command.Parameters.AddWithValue("@UpdatedBy", (object?)GetActorUserId() ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
    }

    public async Task RemovePushSubscriptionAsync(int userId, string endpoint)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string sql = """
            DELETE FROM PushSubscriptions
            WHERE UserId = @UserId
              AND EndpointHash = HASHBYTES('SHA2_256', @Endpoint);
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@Endpoint", endpoint);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<IReadOnlyList<PushSubscriptionRecord>> GetPushSubscriptionsAsync(int userId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT Id, UserId, Endpoint, P256dh, Auth
            FROM PushSubscriptions
            WHERE UserId = @UserId;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@UserId", userId);

        var result = new List<PushSubscriptionRecord>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result.Add(new PushSubscriptionRecord
            {
                Id = reader.GetInt32(0),
                UserId = reader.GetInt32(1),
                Endpoint = reader.GetString(2),
                P256dh = reader.GetString(3),
                Auth = reader.GetString(4)
            });
        }

        return result;
    }

    private static HashSet<int> ParseMentionedUserIds(string? csv)
    {
        var result = new HashSet<int>();
        if (string.IsNullOrWhiteSpace(csv))
        {
            return result;
        }

        foreach (var token in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(token, out var id) && id > 0)
            {
                result.Add(id);
            }
        }

        return result;
    }

    private static async Task<HashSet<int>> ResolveActiveUserIdsAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        IEnumerable<int> userIds)
    {
        var normalized = userIds.Where(x => x > 0).Distinct().ToList();
        if (normalized.Count == 0)
        {
            return [];
        }

        const string sql = """
            SELECT Id
            FROM Users
            WHERE IsActive = 1
              AND Id = @Id;
            """;

        var result = new HashSet<int>();
        foreach (var userId in normalized)
        {
            await using var command = new SqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("@Id", userId);
            var id = await command.ExecuteScalarAsync();
            if (id is not null && id != DBNull.Value)
            {
                result.Add(Convert.ToInt32(id));
            }
        }

        return result;
    }

    private static async Task<HashSet<int>> GetExistingMentionedUserIdsAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        int issueId,
        string sourceType)
    {
        const string sql = """
            SELECT MentionedUserId
            FROM Mentions
            WHERE IssueId = @IssueId
              AND SourceType = @SourceType;
            """;

        await using var command = new SqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("@IssueId", issueId);
        command.Parameters.AddWithValue("@SourceType", sourceType);

        await using var reader = await command.ExecuteReaderAsync();
        var result = new HashSet<int>();
        while (await reader.ReadAsync())
        {
            result.Add(reader.GetInt32(0));
        }

        return result;
    }

    private async Task SyncIssueDescriptionMentionsAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        int issueId,
        string description,
        string? mentionedUserIdsCsv,
        int mentionedByUserId)
    {
        var issueKey = await GetIssueKeyByIssueIdAsync(connection, transaction, issueId);
        var projectKey = await GetProjectKeyByIssueIdAsync(connection, transaction, issueId);
        var targetIds = await ResolveActiveUserIdsAsync(connection, transaction, ParseMentionedUserIds(mentionedUserIdsCsv));

        var existingIds = await GetExistingMentionedUserIdsAsync(connection, transaction, issueId, MentionSourceIssueDescription);

        var toAdd = targetIds.Where(x => !existingIds.Contains(x)).ToList();
        var toRemove = existingIds.Where(x => !targetIds.Contains(x)).ToList();

        foreach (var userId in toAdd)
        {
            await InsertMentionAndNotificationAsync(
                connection,
                transaction,
                issueId,
                null,
                MentionSourceIssueDescription,
                mentionedByUserId,
                userId,
                $"You were mentioned in issue {issueKey} description.",
                $"Mention in {issueKey}",
                $"/Issues/Details/{issueId}",
                issueKey,
                projectKey);
        }

        foreach (var userId in toRemove)
        {
            const string deleteSql = """
                DELETE FROM Mentions
                WHERE IssueId = @IssueId
                  AND MentionedUserId = @MentionedUserId
                  AND SourceType = @SourceType;
                """;
            await using var deleteCommand = new SqlCommand(deleteSql, connection, transaction);
            deleteCommand.Parameters.AddWithValue("@IssueId", issueId);
            deleteCommand.Parameters.AddWithValue("@MentionedUserId", userId);
            deleteCommand.Parameters.AddWithValue("@SourceType", MentionSourceIssueDescription);
            await deleteCommand.ExecuteNonQueryAsync();
        }
    }

    private async Task CreateCommentMentionNotificationsAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        int issueId,
        int commentId,
        string body,
        string? mentionedUserIdsCsv,
        int mentionedByUserId)
    {
        var issueKey = await GetIssueKeyByIssueIdAsync(connection, transaction, issueId);
        var projectKey = await GetProjectKeyByIssueIdAsync(connection, transaction, issueId);
        var mentionedUserIds = await ResolveActiveUserIdsAsync(connection, transaction, ParseMentionedUserIds(mentionedUserIdsCsv));

        foreach (var userId in mentionedUserIds)
        {
            await InsertMentionAndNotificationAsync(
                connection,
                transaction,
                issueId,
                commentId,
                MentionSourceComment,
                mentionedByUserId,
                userId,
                $"You were mentioned in a comment on {issueKey}.",
                $"Mention in {issueKey}",
                $"/Issues/Details/{issueId}",
                issueKey,
                projectKey);
        }
    }

    private static async Task<string> GetIssueKeyByIssueIdAsync(SqlConnection connection, SqlTransaction transaction, int issueId)
    {
        const string sql = "SELECT IssueKey FROM Issues WHERE Id = @IssueId;";
        await using var command = new SqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("@IssueId", issueId);
        var issueKey = await command.ExecuteScalarAsync();
        return issueKey is string key && !string.IsNullOrWhiteSpace(key)
            ? key
            : $"Issue #{issueId}";
    }

    private async Task InsertMentionAndNotificationAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        int issueId,
        int? commentId,
        string sourceType,
        int mentionedByUserId,
        int mentionedUserId,
        string notificationBody,
        string notificationTitle,
        string url,
        string issueKey,
        string projectKey)
    {
        const string mentionSql = """
            DECLARE @Inserted TABLE (Id INT, CreatedUtc DATETIME2(3));

            IF NOT EXISTS (
                SELECT 1
                FROM Mentions
                WHERE SourceType = @SourceType
                  AND IssueId = @IssueId
                  AND ISNULL(CommentId, -1) = ISNULL(@CommentId, -1)
                  AND MentionedUserId = @MentionedUserId
            )
            BEGIN
                INSERT INTO Mentions
                (IssueId, CommentId, SourceType, MentionedUserId, MentionedByUserId, CreatedUtc, UpdatedUtc, CreatedBy, UpdatedBy)
                VALUES
                (@IssueId, @CommentId, @SourceType, @MentionedUserId, @MentionedByUserId, SYSUTCDATETIME(), NULL, @MentionedByUserId, NULL);

                INSERT INTO Notifications
                (UserId, [Type], Title, Body, Url, IsRead, ReadUtc, CreatedUtc, UpdatedUtc, CreatedBy, UpdatedBy)
                OUTPUT inserted.Id, inserted.CreatedUtc INTO @Inserted(Id, CreatedUtc)
                VALUES
                (@MentionedUserId, N'Mention', @Title, @Body, @Url, 0, NULL, SYSUTCDATETIME(), NULL, @MentionedByUserId, NULL);
            END;

            SELECT TOP (1) Id, CreatedUtc FROM @Inserted;
            """;

        await using var command = new SqlCommand(mentionSql, connection, transaction);
        command.Parameters.AddWithValue("@IssueId", issueId);
        command.Parameters.Add("@CommentId", SqlDbType.Int).Value = commentId ?? (object)DBNull.Value;
        command.Parameters.AddWithValue("@SourceType", sourceType);
        command.Parameters.AddWithValue("@MentionedUserId", mentionedUserId);
        command.Parameters.AddWithValue("@MentionedByUserId", mentionedByUserId);
        command.Parameters.AddWithValue("@Title", notificationTitle);
        command.Parameters.AddWithValue("@Body", notificationBody);
        command.Parameters.AddWithValue("@Url", url);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return;
        }

        var notificationId = reader.GetInt32(0);
        var createdUtc = reader.GetDateTime(1);

        await DispatchNotificationAsync(new NotificationPayload(
            mentionedUserId,
            "Mention",
            notificationTitle,
            notificationBody,
            url,
            issueKey,
            projectKey,
            notificationId,
            createdUtc));
    }

    private static async Task<string> GetProjectKeyByIssueIdAsync(SqlConnection connection, SqlTransaction transaction, int issueId)
    {
        const string sql = """
            SELECT p.[Key]
            FROM Issues i
            INNER JOIN Projects p ON p.Id = i.ProjectId
            WHERE i.Id = @IssueId;
            """;
        await using var command = new SqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("@IssueId", issueId);
        var key = (string?)await command.ExecuteScalarAsync();
        return string.IsNullOrWhiteSpace(key) ? string.Empty : key;
    }

    private static async Task<string> GetProjectKeyAsync(SqlConnection connection, SqlTransaction transaction, int projectId)
    {
        const string sql = "SELECT [Key] FROM Projects WHERE Id = @ProjectId;";
        await using var command = new SqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        var key = (string?)await command.ExecuteScalarAsync();
        return string.IsNullOrWhiteSpace(key)
            ? throw new InvalidOperationException("Selected project was not found.")
            : key;
    }

    private static async Task<int> GetNextIssueNumberAsync(SqlConnection connection, SqlTransaction transaction, int projectId)
    {
        const string sql = """
            SELECT ISNULL(MAX(CAST(SUBSTRING(IssueKey, CHARINDEX('-', IssueKey) + 1, 20) AS INT)), 0) + 1
            FROM Issues
            WHERE ProjectId = @ProjectId;
            """;

        await using var command = new SqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private async Task<Dictionary<string, ProjectSummary>> GetProjectSummariesAsync(SqlConnection connection)
    {
        if (IsPlatformActorWithoutOrgScope())
        {
            return new Dictionary<string, ProjectSummary>(StringComparer.OrdinalIgnoreCase);
        }

        var actorUserId = GetActorUserId();
        var actorOrgId = GetActorOrgId();
        // Org-scoped users must have OrgId; never treat null as "all orgs" for non-BA.
        // BA only reaches here when OrgContext is set (GetActorOrgId non-null).
        const string sql = """
            SELECT p.Id, p.[Key], p.[Name], p.[Description], p.DeliveryModel,
                   CONCAT(u.FirstName, ' ', u.LastName) AS LeadName
            FROM Projects p
            INNER JOIN Users u ON u.Id = p.LeadUserId
            WHERE (@OrgId IS NULL OR p.OrgId = @OrgId)
              AND (@ActorUserId IS NULL OR EXISTS (
                    SELECT 1
                    FROM UserProjectRights upr
                    WHERE upr.ProjectId = p.Id
                      AND upr.UserId = @ActorUserId
            ));
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@ActorUserId", SqlDbType.Int).Value = actorUserId ?? (object)DBNull.Value;
        command.Parameters.Add("@OrgId", SqlDbType.Int).Value = actorOrgId ?? (object)DBNull.Value;
        await using var reader = await command.ExecuteReaderAsync();
        var result = new Dictionary<string, ProjectSummary>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync())
        {
            var project = new ProjectSummary
            {
                Id = reader.GetInt32(0),
                Key = reader.GetString(1),
                Name = reader.GetString(2),
                Description = reader.GetString(3),
                DeliveryModel = reader.GetString(4),
                Lead = reader.GetString(5)
            };
            result[project.Key] = project;
        }

        return result;
    }

    private static async Task<IReadOnlyList<ProjectContributor>> GetProjectContributorsAsync(
        SqlConnection connection, int projectId)
    {
        const string sql = """
            SELECT DISTINCT u.Id, CONCAT(u.FirstName, N' ', u.LastName) AS FullName
            FROM Users u
            WHERE u.Id = (SELECT p.LeadUserId FROM Projects p WHERE p.Id = @Id)
               OR u.Id IN (SELECT i.AssigneeUserId FROM Issues i WHERE i.ProjectId = @Id)
               OR u.Id IN (SELECT i.ReporterUserId FROM Issues i WHERE i.ProjectId = @Id)
               OR u.Id IN (
                    SELECT c.AuthorUserId
                    FROM Comments c
                    INNER JOIN Issues i ON i.Id = c.IssueId
                    WHERE i.ProjectId = @Id
                  );
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Id", projectId);

        await using var reader = await command.ExecuteReaderAsync();
        var list = new List<ProjectContributor>();
        while (await reader.ReadAsync())
        {
            list.Add(new ProjectContributor
            {
                UserId = reader.GetInt32(0),
                DisplayName = reader.GetString(1)
            });
        }

        return list
            .OrderBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static async Task<List<IssueSummary>> GetIssueSummariesAsync(
        SqlConnection connection,
        string? search,
        string? status,
        int? projectId,
        string? issueType = null,
        string? priority = null,
        string? assigneeSubstr = null,
        int? actorUserId = null,
        int? sprintId = null,
        bool onlyUnassignedSprint = false)
    {
        const string sql = """
            SELECT i.Id, i.IssueKey, i.Title, i.Summary, p.[Key], i.Priority, i.Status, i.IssueType,
                   CONCAT(ua.FirstName, ' ', ua.LastName) AS AssigneeName, i.AssigneeUserId,
                   i.StartDate, i.EndDate, ISNULL(i.UpdatedUtc, i.CreatedUtc) AS UpdatedUtc
            FROM Issues i
            INNER JOIN Projects p ON p.Id = i.ProjectId
            INNER JOIN Users ua ON ua.Id = i.AssigneeUserId
            WHERE ISNULL(i.IsArchived, 0) = 0
              AND (@ProjectId IS NULL OR i.ProjectId = @ProjectId)
              AND (@SprintId IS NULL OR i.SprintId = @SprintId)
              AND (@OnlyUnassignedSprint = 0 OR i.SprintId IS NULL)
              AND (
                    @ActorUserId IS NULL
                    OR EXISTS (
                        SELECT 1
                        FROM UserProjectRights upr
                        WHERE upr.ProjectId = i.ProjectId
                          AND upr.UserId = @ActorUserId
                    )
                  )
              AND (@Status IS NULL OR @Status = N'' OR i.Status = @Status)
              AND (@IssueType IS NULL OR @IssueType = N'' OR i.IssueType = @IssueType)
              AND (@Priority IS NULL OR @Priority = N'' OR i.Priority = @Priority)
              AND (
                    @AssigneeSubstr IS NULL
                    OR @AssigneeSubstr = N''
                    OR CONCAT(ua.FirstName, N' ', ua.LastName) LIKE N'%' + @AssigneeSubstr + N'%'
                  )
              AND (
                    @Search IS NULL
                    OR @Search = N''
                    OR i.Title LIKE N'%' + @Search + N'%'
                    OR i.Summary LIKE N'%' + @Search + N'%'
                    OR i.IssueKey LIKE N'%' + @Search + N'%'
                    OR CONCAT(ua.FirstName, N' ', ua.LastName) LIKE N'%' + @Search + N'%'
                  )
            ORDER BY i.UpdatedUtc DESC, i.CreatedUtc DESC;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@ProjectId", SqlDbType.Int).Value = projectId ?? (object)DBNull.Value;
        command.Parameters.Add("@SprintId", SqlDbType.Int).Value = sprintId ?? (object)DBNull.Value;
        command.Parameters.AddWithValue("@OnlyUnassignedSprint", onlyUnassignedSprint ? 1 : 0);
        command.Parameters.Add("@ActorUserId", SqlDbType.Int).Value = actorUserId ?? (object)DBNull.Value;
        command.Parameters.Add("@Status", SqlDbType.NVarChar, 40).Value = string.IsNullOrWhiteSpace(status) ? DBNull.Value : status;
        command.Parameters.Add("@Search", SqlDbType.NVarChar, 140).Value = string.IsNullOrWhiteSpace(search) ? DBNull.Value : search;
        command.Parameters.Add("@IssueType", SqlDbType.NVarChar, 24).Value = string.IsNullOrWhiteSpace(issueType) ? DBNull.Value : issueType;
        command.Parameters.Add("@Priority", SqlDbType.NVarChar, 24).Value = string.IsNullOrWhiteSpace(priority) ? DBNull.Value : priority;
        command.Parameters.Add("@AssigneeSubstr", SqlDbType.NVarChar, 80).Value = string.IsNullOrWhiteSpace(assigneeSubstr) ? DBNull.Value : assigneeSubstr;

        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<IssueSummary>();
        while (await reader.ReadAsync())
        {
            result.Add(new IssueSummary
            {
                Id = reader.GetInt32(0),
                IssueKey = reader.GetString(1),
                Title = reader.GetString(2),
                Summary = reader.GetString(3),
                ProjectKey = reader.GetString(4),
                Priority = reader.GetString(5),
                Status = reader.GetString(6),
                IssueType = reader.GetString(7),
                Assignee = reader.GetString(8),
                AssigneeUserId = reader.GetInt32(9),
                StartDate = reader.IsDBNull(10) ? null : reader.GetDateTime(10),
                EndDate = reader.IsDBNull(11) ? null : reader.GetDateTime(11),
                UpdatedUtc = reader.GetDateTime(12)
            });
        }

        return result;
    }

    private async Task CreateDatabaseIfNeededAsync()
    {
        var builder = new SqlConnectionStringBuilder(_connectionString);
        var databaseName = builder.InitialCatalog;
        if (string.IsNullOrWhiteSpace(databaseName))
        {
            throw new InvalidOperationException("Initial Catalog must be configured.");
        }

        var escapedDatabaseName = databaseName.Replace("]", "]]", StringComparison.Ordinal);
        var escapedLiteral = databaseName.Replace("'", "''", StringComparison.Ordinal);
        builder.InitialCatalog = "master";

        await using var connection = new SqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        var sql = $"IF DB_ID(N'{escapedLiteral}') IS NULL CREATE DATABASE [{escapedDatabaseName}];";
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task EnsureSchemaAsync(SqlConnection connection)
    {
        const string sql = """
            IF OBJECT_ID(N'Users', N'U') IS NULL
            BEGIN
                CREATE TABLE Users
                (
                    Id INT IDENTITY(1,1) PRIMARY KEY,
                    FirstName NVARCHAR(80) NOT NULL,
                    LastName NVARCHAR(80) NOT NULL,
                    Email NVARCHAR(200) NOT NULL UNIQUE,
                    PasswordHash NVARCHAR(255) NOT NULL,
                    [Role] NVARCHAR(20) NOT NULL CONSTRAINT DF_Users_Role DEFAULT (N'ReadOnly'),
                    IsActive BIT NOT NULL CONSTRAINT DF_Users_IsActive DEFAULT (1),
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_Users_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    UpdatedUtc DATETIME2(3) NULL,
                    CreatedBy INT NULL,
                    UpdatedBy INT NULL,
                    CONSTRAINT FK_Users_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES Users(Id),
                    CONSTRAINT FK_Users_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES Users(Id)
                );
            END;

            IF OBJECT_ID(N'Projects', N'U') IS NULL
            BEGIN
                CREATE TABLE Projects
                (
                    Id INT IDENTITY(1,1) PRIMARY KEY,
                    [Key] NVARCHAR(16) NOT NULL UNIQUE,
                    [Name] NVARCHAR(120) NOT NULL,
                    [Description] NVARCHAR(400) NOT NULL,
                    LeadUserId INT NOT NULL,
                    DeliveryModel NVARCHAR(24) NOT NULL CONSTRAINT DF_Projects_DeliveryModel DEFAULT (N'Kanban'),
                    IsActive BIT NOT NULL CONSTRAINT DF_Projects_IsActive DEFAULT (1),
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_Projects_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    UpdatedUtc DATETIME2(3) NULL,
                    CreatedBy INT NULL,
                    UpdatedBy INT NULL,
                    CONSTRAINT CK_Projects_DeliveryModel CHECK (DeliveryModel IN (N'Waterfall', N'Scrum', N'Kanban', N'Hybrid', N'Agile')),
                    CONSTRAINT FK_Projects_Users_Lead FOREIGN KEY (LeadUserId) REFERENCES Users(Id),
                    CONSTRAINT FK_Projects_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES Users(Id),
                    CONSTRAINT FK_Projects_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES Users(Id)
                );
            END;

            IF COL_LENGTH(N'Projects', N'DeliveryModel') IS NULL
            BEGIN
                EXEC(N'ALTER TABLE Projects ADD DeliveryModel NVARCHAR(24) NULL;');
                EXEC(N'UPDATE Projects SET DeliveryModel = N''Kanban'' WHERE DeliveryModel IS NULL;');
                EXEC(N'ALTER TABLE Projects ALTER COLUMN DeliveryModel NVARCHAR(24) NOT NULL;');
            END;

            IF COL_LENGTH(N'Projects', N'DeliveryModel') IS NOT NULL
               AND OBJECT_ID(N'DF_Projects_DeliveryModel', N'D') IS NULL
            BEGIN
                EXEC(N'ALTER TABLE Projects ADD CONSTRAINT DF_Projects_DeliveryModel DEFAULT (N''Kanban'') FOR DeliveryModel;');
            END;

            IF COL_LENGTH(N'Projects', N'DeliveryModel') IS NOT NULL
               AND OBJECT_ID(N'CK_Projects_DeliveryModel', N'C') IS NULL
            BEGIN
                EXEC(N'ALTER TABLE Projects ADD CONSTRAINT CK_Projects_DeliveryModel CHECK (DeliveryModel IN (N''Waterfall'', N''Scrum'', N''Kanban'', N''Hybrid'', N''Agile''));');
            END;

            IF OBJECT_ID(N'ProjectWorkflows', N'U') IS NULL
            BEGIN
                CREATE TABLE ProjectWorkflows
                (
                    Id INT IDENTITY(1,1) PRIMARY KEY,
                    ProjectId INT NOT NULL,
                    WorkflowJson NVARCHAR(MAX) NOT NULL,
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_ProjectWorkflows_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    UpdatedUtc DATETIME2(3) NULL,
                    CreatedBy INT NULL,
                    UpdatedBy INT NULL,
                    CONSTRAINT UX_ProjectWorkflows_Project UNIQUE (ProjectId),
                    CONSTRAINT FK_ProjectWorkflows_Projects FOREIGN KEY (ProjectId) REFERENCES Projects(Id) ON DELETE CASCADE,
                    CONSTRAINT FK_ProjectWorkflows_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES Users(Id),
                    CONSTRAINT FK_ProjectWorkflows_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES Users(Id)
                );
            END;

            IF OBJECT_ID(N'UserProjectRights', N'U') IS NULL
            BEGIN
                CREATE TABLE UserProjectRights
                (
                    UserId INT NOT NULL,
                    ProjectId INT NOT NULL,
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_UserProjectRights_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    CreatedBy INT NULL,
                    CONSTRAINT PK_UserProjectRights PRIMARY KEY (UserId, ProjectId),
                    CONSTRAINT FK_UserProjectRights_Users FOREIGN KEY (UserId) REFERENCES Users(Id) ON DELETE CASCADE,
                    CONSTRAINT FK_UserProjectRights_Projects FOREIGN KEY (ProjectId) REFERENCES Projects(Id) ON DELETE CASCADE,
                    CONSTRAINT FK_UserProjectRights_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES Users(Id)
                );
                CREATE INDEX IX_UserProjectRights_ProjectId ON UserProjectRights(ProjectId);
            END;

            IF OBJECT_ID(N'Issues', N'U') IS NULL
            BEGIN
                CREATE TABLE Issues
                (
                    Id INT IDENTITY(1,1) PRIMARY KEY,
                    ProjectId INT NOT NULL,
                    IssueKey NVARCHAR(24) NOT NULL UNIQUE,
                    Title NVARCHAR(140) NOT NULL,
                    Summary NVARCHAR(240) NOT NULL,
                    [Description] NVARCHAR(MAX) NOT NULL,
                    IssueType NVARCHAR(24) NOT NULL,
                    Priority NVARCHAR(24) NOT NULL,
                    Status NVARCHAR(24) NOT NULL,
                    AssigneeUserId INT NOT NULL,
                    ReporterUserId INT NOT NULL,
                    StoryPoints INT NULL,
                    StartDate DATE NULL,
                    EndDate DATE NULL,
                    CreatedUtc DATETIME2 NOT NULL,
                    UpdatedUtc DATETIME2 NULL,
                    CreatedBy INT NULL,
                    UpdatedBy INT NULL,
                    CONSTRAINT FK_Issues_Projects FOREIGN KEY (ProjectId) REFERENCES Projects(Id),
                    CONSTRAINT FK_Issues_Users_Assignee FOREIGN KEY (AssigneeUserId) REFERENCES Users(Id),
                    CONSTRAINT FK_Issues_Users_Reporter FOREIGN KEY (ReporterUserId) REFERENCES Users(Id),
                    CONSTRAINT FK_Issues_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES Users(Id),
                    CONSTRAINT FK_Issues_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES Users(Id)
                );
            END;

            IF COL_LENGTH(N'Issues', N'StartDate') IS NULL
            BEGIN
                ALTER TABLE Issues ADD StartDate DATE NULL;
            END;

            IF COL_LENGTH(N'Issues', N'EndDate') IS NULL
            BEGIN
                ALTER TABLE Issues ADD EndDate DATE NULL;
            END;

            IF OBJECT_ID(N'IssueParentLinks', N'U') IS NULL
            BEGIN
                CREATE TABLE IssueParentLinks
                (
                    ChildIssueId INT NOT NULL PRIMARY KEY,
                    ParentIssueId INT NOT NULL,
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_IssueParentLinks_Created DEFAULT (SYSUTCDATETIME()),
                    UpdatedUtc DATETIME2(3) NULL,
                    CreatedBy INT NULL,
                    UpdatedBy INT NULL,
                    CONSTRAINT FK_IssueParentLinks_Child FOREIGN KEY (ChildIssueId) REFERENCES Issues(Id) ON DELETE CASCADE,
                    CONSTRAINT FK_IssueParentLinks_Parent FOREIGN KEY (ParentIssueId) REFERENCES Issues(Id) ON DELETE NO ACTION,
                    CONSTRAINT FK_IssueParentLinks_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES Users(Id),
                    CONSTRAINT FK_IssueParentLinks_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES Users(Id)
                );
                CREATE NONCLUSTERED INDEX IX_IssueParentLinks_Parent ON IssueParentLinks(ParentIssueId);
            END;

            IF OBJECT_ID(N'IssueParentLinks', N'U') IS NOT NULL
                AND EXISTS (
                    SELECT 1
                    FROM sys.foreign_keys fk
                    WHERE fk.name = N'FK_IssueParentLinks_Parent'
                      AND fk.parent_object_id = OBJECT_ID(N'IssueParentLinks')
                      AND fk.delete_referential_action = 1
                )
            BEGIN
                ALTER TABLE IssueParentLinks DROP CONSTRAINT FK_IssueParentLinks_Parent;
                ALTER TABLE IssueParentLinks
                    WITH CHECK
                    ADD CONSTRAINT FK_IssueParentLinks_Parent
                    FOREIGN KEY (ParentIssueId) REFERENCES Issues (Id) ON DELETE NO ACTION;
            END;

            IF OBJECT_ID(N'Comments', N'U') IS NULL
            BEGIN
                CREATE TABLE Comments
                (
                    Id INT IDENTITY(1,1) PRIMARY KEY,
                    IssueId INT NOT NULL,
                    AuthorUserId INT NOT NULL,
                    Body NVARCHAR(MAX) NOT NULL,
                    CreatedUtc DATETIME2 NOT NULL,
                    UpdatedUtc DATETIME2(3) NULL,
                    CreatedBy INT NULL,
                    UpdatedBy INT NULL,
                    CONSTRAINT FK_Comments_Issues FOREIGN KEY (IssueId) REFERENCES Issues(Id),
                    CONSTRAINT FK_Comments_Users_Author FOREIGN KEY (AuthorUserId) REFERENCES Users(Id),
                    CONSTRAINT FK_Comments_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES Users(Id),
                    CONSTRAINT FK_Comments_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES Users(Id)
                );
            END;

            IF OBJECT_ID(N'IssueAttachments', N'U') IS NULL
            BEGIN
                CREATE TABLE IssueAttachments
                (
                    Id INT IDENTITY(1,1) PRIMARY KEY,
                    IssueId INT NOT NULL,
                    FileName NVARCHAR(260) NOT NULL,
                    ContentType NVARCHAR(120) NOT NULL,
                    FileSizeBytes BIGINT NOT NULL,
                    Content VARBINARY(MAX) NOT NULL,
                    UploadedByUserId INT NOT NULL,
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_IssueAttachments_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    UpdatedUtc DATETIME2(3) NULL,
                    CreatedBy INT NULL,
                    UpdatedBy INT NULL,
                    CONSTRAINT FK_IssueAttachments_Issues FOREIGN KEY (IssueId) REFERENCES Issues(Id) ON DELETE CASCADE,
                    CONSTRAINT FK_IssueAttachments_Users_UploadedBy FOREIGN KEY (UploadedByUserId) REFERENCES Users(Id),
                    CONSTRAINT FK_IssueAttachments_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES Users(Id),
                    CONSTRAINT FK_IssueAttachments_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES Users(Id)
                );
                CREATE INDEX IX_IssueAttachments_IssueId_CreatedUtc ON IssueAttachments(IssueId, CreatedUtc DESC);
            END;

            IF OBJECT_ID(N'Notifications', N'U') IS NULL
            BEGIN
                CREATE TABLE Notifications
                (
                    Id INT IDENTITY(1,1) PRIMARY KEY,
                    UserId INT NOT NULL,
                    [Type] NVARCHAR(32) NOT NULL,
                    Title NVARCHAR(180) NOT NULL,
                    Body NVARCHAR(600) NOT NULL,
                    Url NVARCHAR(300) NOT NULL,
                    IsRead BIT NOT NULL CONSTRAINT DF_Notifications_IsRead DEFAULT (0),
                    ReadUtc DATETIME2(3) NULL,
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_Notifications_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    UpdatedUtc DATETIME2(3) NULL,
                    CreatedBy INT NULL,
                    UpdatedBy INT NULL,
                    CONSTRAINT FK_Notifications_Users_UserId FOREIGN KEY (UserId) REFERENCES Users(Id),
                    CONSTRAINT FK_Notifications_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES Users(Id),
                    CONSTRAINT FK_Notifications_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES Users(Id)
                );

                CREATE INDEX IX_Notifications_User_Read_Created
                    ON Notifications(UserId, IsRead, CreatedUtc DESC);
            END;

            IF OBJECT_ID(N'PushSubscriptions', N'U') IS NULL
            BEGIN
                CREATE TABLE PushSubscriptions
                (
                    Id INT IDENTITY(1,1) PRIMARY KEY,
                    UserId INT NOT NULL,
                    Endpoint NVARCHAR(1000) NOT NULL,
                    EndpointHash VARBINARY(32) NOT NULL,
                    P256dh NVARCHAR(256) NOT NULL,
                    Auth NVARCHAR(256) NOT NULL,
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_PushSubscriptions_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    UpdatedUtc DATETIME2(3) NULL,
                    CreatedBy INT NULL,
                    UpdatedBy INT NULL,
                    CONSTRAINT FK_PushSubscriptions_Users_UserId FOREIGN KEY (UserId) REFERENCES Users(Id),
                    CONSTRAINT FK_PushSubscriptions_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES Users(Id),
                    CONSTRAINT FK_PushSubscriptions_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES Users(Id)
                );

                CREATE UNIQUE INDEX UX_PushSubscriptions_User_EndpointHash
                    ON PushSubscriptions(UserId, EndpointHash);
            END;

            IF OBJECT_ID(N'Mentions', N'U') IS NULL
            BEGIN
                CREATE TABLE Mentions
                (
                    Id INT IDENTITY(1,1) PRIMARY KEY,
                    IssueId INT NOT NULL,
                    CommentId INT NULL,
                    SourceType NVARCHAR(32) NOT NULL,
                    MentionedUserId INT NOT NULL,
                    MentionedByUserId INT NOT NULL,
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_Mentions_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    UpdatedUtc DATETIME2(3) NULL,
                    CreatedBy INT NULL,
                    UpdatedBy INT NULL,
                    CONSTRAINT FK_Mentions_Issues_IssueId FOREIGN KEY (IssueId) REFERENCES Issues(Id),
                    CONSTRAINT FK_Mentions_Comments_CommentId FOREIGN KEY (CommentId) REFERENCES Comments(Id),
                    CONSTRAINT FK_Mentions_Users_MentionedUserId FOREIGN KEY (MentionedUserId) REFERENCES Users(Id),
                    CONSTRAINT FK_Mentions_Users_MentionedByUserId FOREIGN KEY (MentionedByUserId) REFERENCES Users(Id),
                    CONSTRAINT FK_Mentions_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES Users(Id),
                    CONSTRAINT FK_Mentions_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES Users(Id)
                );

                CREATE UNIQUE INDEX UX_Mentions_Source_User
                    ON Mentions(SourceType, IssueId, CommentId, MentionedUserId);
            END;

            IF OBJECT_ID(N'AuditEvents', N'U') IS NULL
            BEGIN
                CREATE TABLE AuditEvents
                (
                    Id BIGINT IDENTITY(1,1) PRIMARY KEY,
                    EntityType NVARCHAR(32) NOT NULL,
                    EntityId INT NOT NULL,
                    ActionType NVARCHAR(16) NOT NULL,
                    ActorUserId INT NULL,
                    Description NVARCHAR(400) NULL,
                    FieldName NVARCHAR(128) NULL,
                    OldValue NVARCHAR(MAX) NULL,
                    NewValue NVARCHAR(MAX) NULL,
                    CorrelationId UNIQUEIDENTIFIER NULL,
                    IpAddress NVARCHAR(64) NULL,
                    UserAgent NVARCHAR(256) NULL,
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_AuditEvents_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT FK_AuditEvents_Users_ActorUserId FOREIGN KEY (ActorUserId) REFERENCES Users(Id),
                    CONSTRAINT CK_AuditEvents_EntityType CHECK (EntityType IN (N'User', N'Project', N'Issue', N'Comment')),
                    CONSTRAINT CK_AuditEvents_ActionType CHECK (ActionType IN (N'Create', N'Update', N'Delete', N'StatusChange', N'Login'))
                );
            END;

            IF COL_LENGTH('dbo.AuditEvents', 'FieldName') IS NULL
                ALTER TABLE dbo.AuditEvents ADD FieldName NVARCHAR(128) NULL;
            IF COL_LENGTH('dbo.AuditEvents', 'OldValue') IS NULL
                ALTER TABLE dbo.AuditEvents ADD OldValue NVARCHAR(MAX) NULL;
            IF COL_LENGTH('dbo.AuditEvents', 'NewValue') IS NULL
                ALTER TABLE dbo.AuditEvents ADD NewValue NVARCHAR(MAX) NULL;

            -- Defensive re-check before trigger recreation: make sure AuditEvents has merged-change columns.
            IF COL_LENGTH('dbo.AuditEvents', 'FieldName') IS NULL
                ALTER TABLE dbo.AuditEvents ADD FieldName NVARCHAR(128) NULL;
            IF COL_LENGTH('dbo.AuditEvents', 'OldValue') IS NULL
                ALTER TABLE dbo.AuditEvents ADD OldValue NVARCHAR(MAX) NULL;
            IF COL_LENGTH('dbo.AuditEvents', 'NewValue') IS NULL
                ALTER TABLE dbo.AuditEvents ADD NewValue NVARCHAR(MAX) NULL;

            IF OBJECT_ID(N'AuditFieldChanges', N'U') IS NOT NULL
            BEGIN
                EXEC(N'
                    INSERT INTO AuditEvents (EntityType, EntityId, ActionType, ActorUserId, [Description], CreatedUtc, FieldName, OldValue, NewValue, CorrelationId, IpAddress, UserAgent)
                    SELECT
                        ae.EntityType,
                        ae.EntityId,
                        ae.ActionType,
                        ae.ActorUserId,
                        ae.[Description],
                        ae.CreatedUtc,
                        afc.FieldName,
                        afc.OldValue,
                        afc.NewValue,
                        ae.CorrelationId,
                        ae.IpAddress,
                        ae.UserAgent
                    FROM AuditFieldChanges afc
                    INNER JOIN AuditEvents ae ON ae.Id = afc.AuditEventId;
                ');

                DROP TABLE AuditFieldChanges;
            END;

            IF OBJECT_ID(N'UserSessions', N'U') IS NULL
            BEGIN
                CREATE TABLE UserSessions
                (
                    Id UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_UserSessions PRIMARY KEY,
                    UserId INT NOT NULL,
                    RefreshTokenHash NVARCHAR(128) NOT NULL,
                    LastActivityUtc DATETIME2(3) NOT NULL,
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_UserSessions_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    UpdatedUtc DATETIME2(3) NULL,
                    RevokedUtc DATETIME2(3) NULL,
                    UserAgent NVARCHAR(256) NULL,
                    IpAddress NVARCHAR(64) NULL,
                    CreatedBy INT NULL,
                    UpdatedBy INT NULL,
                    CONSTRAINT FK_UserSessions_Users FOREIGN KEY (UserId) REFERENCES Users(Id),
                    CONSTRAINT FK_UserSessions_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES Users(Id),
                    CONSTRAINT FK_UserSessions_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES Users(Id)
                );
                CREATE INDEX IX_UserSessions_UserId ON UserSessions(UserId);
            END;

            IF OBJECT_ID(N'TimesheetEntries', N'U') IS NULL
            BEGIN
                CREATE TABLE TimesheetEntries
                (
                    Id INT IDENTITY(1,1) PRIMARY KEY,
                    UserId INT NOT NULL,
                    ProjectId INT NULL,
                    ProjectName NVARCHAR(120) NULL,
                    WorkDate DATE NOT NULL,
                    Task NVARCHAR(200) NULL,
                    PlannedHours DECIMAL(5,2) NULL,
                    Hours DECIMAL(5,2) NOT NULL,
                    Status NVARCHAR(32) NULL,
                    Notes NVARCHAR(500) NULL,
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_TimesheetEntries_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    UpdatedUtc DATETIME2(3) NULL,
                    CreatedBy INT NULL,
                    UpdatedBy INT NULL,
                    CONSTRAINT FK_TimesheetEntries_Users FOREIGN KEY (UserId) REFERENCES Users(Id),
                    CONSTRAINT FK_TimesheetEntries_Projects FOREIGN KEY (ProjectId) REFERENCES Projects(Id),
                    CONSTRAINT FK_TimesheetEntries_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES Users(Id),
                    CONSTRAINT FK_TimesheetEntries_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES Users(Id),
                    CONSTRAINT CK_TimesheetEntries_Hours CHECK (Hours >= 0 AND Hours <= 24),
                    CONSTRAINT CK_TimesheetEntries_PlannedHours CHECK (PlannedHours IS NULL OR (PlannedHours >= 0 AND PlannedHours <= 24)),
                    CONSTRAINT CK_TimesheetEntries_Project CHECK (
                        (ProjectId IS NOT NULL AND ProjectName IS NULL)
                        OR (ProjectId IS NULL AND ProjectName IS NOT NULL AND LTRIM(RTRIM(ProjectName)) <> N'')
                    )
                );
                CREATE INDEX IX_TimesheetEntries_WorkDate ON TimesheetEntries(WorkDate);
                CREATE INDEX IX_TimesheetEntries_UserId_WorkDate ON TimesheetEntries(UserId, WorkDate);
            END;

            IF OBJECT_ID(N'TimesheetEntries', N'U') IS NOT NULL
            BEGIN
                IF COL_LENGTH('TimesheetEntries', 'ProjectName') IS NULL
                    ALTER TABLE TimesheetEntries ADD ProjectName NVARCHAR(120) NULL;

                IF COL_LENGTH('TimesheetEntries', 'Task') IS NULL
                    ALTER TABLE TimesheetEntries ADD Task NVARCHAR(200) NULL;

                IF COL_LENGTH('TimesheetEntries', 'PlannedHours') IS NULL
                    ALTER TABLE TimesheetEntries ADD PlannedHours DECIMAL(5,2) NULL;

                IF COL_LENGTH('TimesheetEntries', 'Status') IS NULL
                    ALTER TABLE TimesheetEntries ADD Status NVARCHAR(32) NULL;

                IF EXISTS (
                    SELECT 1
                    FROM sys.columns
                    WHERE object_id = OBJECT_ID(N'TimesheetEntries')
                      AND name = N'ProjectId'
                      AND is_nullable = 0
                )
                BEGIN
                    ALTER TABLE TimesheetEntries ALTER COLUMN ProjectId INT NULL;
                END;

                IF EXISTS (
                    SELECT 1
                    FROM sys.indexes
                    WHERE object_id = OBJECT_ID(N'TimesheetEntries')
                      AND name = N'UX_TimesheetEntries_User_Project_Date'
                )
                BEGIN
                    DROP INDEX UX_TimesheetEntries_User_Project_Date ON TimesheetEntries;
                END;

                IF EXISTS (
                    SELECT 1
                    FROM sys.indexes
                    WHERE object_id = OBJECT_ID(N'TimesheetEntries')
                      AND name = N'UX_TimesheetEntries_User_ProjectId_Date'
                )
                BEGIN
                    DROP INDEX UX_TimesheetEntries_User_ProjectId_Date ON TimesheetEntries;
                END;

                IF EXISTS (
                    SELECT 1
                    FROM sys.indexes
                    WHERE object_id = OBJECT_ID(N'TimesheetEntries')
                      AND name = N'UX_TimesheetEntries_User_ProjectName_Date'
                )
                BEGIN
                    DROP INDEX UX_TimesheetEntries_User_ProjectName_Date ON TimesheetEntries;
                END;

                IF NOT EXISTS (
                    SELECT 1
                    FROM sys.indexes
                    WHERE object_id = OBJECT_ID(N'TimesheetEntries')
                      AND name = N'IX_TimesheetEntries_UserId_WorkDate'
                )
                BEGIN
                    CREATE INDEX IX_TimesheetEntries_UserId_WorkDate ON TimesheetEntries(UserId, WorkDate);
                END;

                IF NOT EXISTS (
                    SELECT 1
                    FROM sys.check_constraints
                    WHERE parent_object_id = OBJECT_ID(N'TimesheetEntries')
                      AND name = N'CK_TimesheetEntries_Project'
                )
                BEGIN
                    ALTER TABLE TimesheetEntries ADD CONSTRAINT CK_TimesheetEntries_Project CHECK (
                        (ProjectId IS NOT NULL AND ProjectName IS NULL)
                        OR (ProjectId IS NULL AND ProjectName IS NOT NULL AND LTRIM(RTRIM(ProjectName)) <> N'')
                    );
                END;
            END;

            IF COL_LENGTH('UserSessions', 'RememberMe') IS NOT NULL
            BEGIN
                DECLARE @UserSessionsRememberMeDef sysname;
                DECLARE @UserSessionsDropDefSql NVARCHAR(600);
                SELECT @UserSessionsRememberMeDef = d.name
                FROM sys.default_constraints d
                INNER JOIN sys.columns c ON d.parent_object_id = c.object_id AND d.parent_column_id = c.column_id
                WHERE c.object_id = OBJECT_ID('UserSessions') AND c.name = N'RememberMe';
                IF @UserSessionsRememberMeDef IS NOT NULL
                BEGIN
                    SET @UserSessionsDropDefSql = N'ALTER TABLE UserSessions DROP CONSTRAINT ' + QUOTENAME(@UserSessionsRememberMeDef);
                    EXEC(@UserSessionsDropDefSql);
                END
                ALTER TABLE UserSessions DROP COLUMN RememberMe;
            END;

            /* Align existing minimal schemas with WorkOps/Database/fresh-db.sql (needed by audit triggers). */
            IF OBJECT_ID(N'Roles', N'U') IS NULL
            BEGIN
                CREATE TABLE Roles
                (
                    [Code] NVARCHAR(20) NOT NULL PRIMARY KEY,
                    [Name] NVARCHAR(100) NOT NULL,
                    [Description] NVARCHAR(400) NULL,
                    IsSystemRole BIT NOT NULL CONSTRAINT DF_Roles_IsSystemRole DEFAULT(1)
                );
            END;
            MERGE Roles AS t
            USING (VALUES
                (N'BusinessAdmin', N'Business Admin', N'Super-admin: approve organizations and manage the platform.'),
                (N'Admin', N'Admin', N'User and access management; read-only on projects and work items.'),
                (N'ProjectAdmin', N'Manager / Project Admin', N'Manages projects and work items, but not user administration.'),
                (N'Contributor', N'Editor / Contributor', N'Can create and update work items and view reports.'),
                (N'ReadOnly', N'Viewer / ReadOnly', N'Can view projects, work items, and reports but cannot modify business data.')
            ) AS s([Code], [Name], [Description])
            ON t.[Code] = s.[Code]
            WHEN MATCHED THEN UPDATE SET t.[Name] = s.[Name], t.[Description] = s.[Description], t.IsSystemRole = 1
            WHEN NOT MATCHED THEN
                INSERT ([Code], [Name], [Description], IsSystemRole) VALUES (s.[Code], s.[Name], s.[Description], 1);

            IF OBJECT_ID(N'Permissions', N'U') IS NULL
            BEGIN
                CREATE TABLE Permissions
                (
                    [Code] NVARCHAR(64) NOT NULL CONSTRAINT PK_Permissions PRIMARY KEY,
                    [Description] NVARCHAR(400) NULL
                );
            END;
            IF OBJECT_ID(N'RolePermissions', N'U') IS NULL
            BEGIN
                CREATE TABLE RolePermissions
                (
                    RoleCode NVARCHAR(20) NOT NULL,
                    PermissionCode NVARCHAR(64) NOT NULL,
                    CONSTRAINT PK_RolePermissions PRIMARY KEY (RoleCode, PermissionCode),
                    CONSTRAINT FK_RolePermissions_Roles FOREIGN KEY (RoleCode) REFERENCES Roles([Code]),
                    CONSTRAINT FK_RolePermissions_Permissions FOREIGN KEY (PermissionCode) REFERENCES Permissions([Code])
                );
            END;

            MERGE Permissions AS tp
            USING (VALUES
                (N'Users.Manage', N'Manage users and onboarding.'),
                (N'Projects.Manage', N'Create and configure projects.'),
                (N'WorkItems.Edit', N'Create and update issues / work items.'),
                (N'Reports.View', N'Access reporting and dashboards.'),
                (N'Orgs.Manage', N'Approve and manage organizations (Business Admin).')
            ) AS sp([Code], [Description])
            ON tp.[Code] = sp.[Code]
            WHEN MATCHED THEN UPDATE SET tp.[Description] = sp.[Description]
            WHEN NOT MATCHED THEN
                INSERT ([Code], [Description]) VALUES (sp.[Code], sp.[Description]);

            MERGE RolePermissions AS trp
            USING (VALUES
                (N'BusinessAdmin', N'Orgs.Manage'), (N'BusinessAdmin', N'Reports.View'),
                (N'Admin', N'Users.Manage'), (N'Admin', N'Reports.View'),
                (N'ProjectAdmin', N'Projects.Manage'), (N'ProjectAdmin', N'WorkItems.Edit'), (N'ProjectAdmin', N'Reports.View'),
                (N'Contributor', N'WorkItems.Edit'), (N'Contributor', N'Reports.View'),
                (N'ReadOnly', N'Reports.View')
            ) AS srp(RoleCode, PermissionCode)
            ON trp.RoleCode = srp.RoleCode AND trp.PermissionCode = srp.PermissionCode
            WHEN NOT MATCHED THEN
                INSERT (RoleCode, PermissionCode) VALUES (srp.RoleCode, srp.PermissionCode);

            IF OBJECT_ID(N'RolePermissions', N'U') IS NOT NULL
                DELETE FROM RolePermissions WHERE RoleCode = N'ProjectAdmin' AND PermissionCode = N'Users.Manage';

            IF COL_LENGTH('Users', 'IsActive') IS NULL
                ALTER TABLE Users ADD IsActive BIT NOT NULL CONSTRAINT DF_Users_IsActive_Rtm DEFAULT(1);
            IF COL_LENGTH('Users', 'Designation') IS NULL
            BEGIN
                ALTER TABLE Users ADD Designation NVARCHAR(50) NULL;
                EXEC(N'UPDATE Users SET Designation = N'''' WHERE Designation IS NULL;');
                ALTER TABLE Users ALTER COLUMN Designation NVARCHAR(50) NOT NULL;
            END
            IF COL_LENGTH('Users', 'Role') IS NULL
                ALTER TABLE Users ADD [Role] NVARCHAR(20) NULL;
            IF COL_LENGTH('Users', 'Role') IS NOT NULL
                EXEC(N'UPDATE Users SET [Role] = N''ReadOnly'' WHERE [Role] IS NULL;');
            IF COL_LENGTH('Users', 'Role') IS NOT NULL
                EXEC(N'
                    UPDATE Users
                    SET [Role] = CASE [Role]
                        WHEN N''User'' THEN N''Contributor''
                        WHEN N''Manager'' THEN N''ProjectAdmin''
                        WHEN N''Editor'' THEN N''Contributor''
                        WHEN N''Viewer'' THEN N''ReadOnly''
                        ELSE [Role]
                    END
                    WHERE [Role] IN (N''User'', N''Manager'', N''Editor'', N''Viewer'');
                ');
            IF COL_LENGTH('Users', 'Role') IS NOT NULL
                EXEC(N'ALTER TABLE Users ALTER COLUMN [Role] NVARCHAR(20) NOT NULL;');
            IF COL_LENGTH('Users', 'Role') IS NOT NULL
                EXEC(N'
                    IF NOT EXISTS (SELECT 1 FROM Users WHERE [Role] = N''Admin'' AND IsActive = 1)
                       AND EXISTS (SELECT 1 FROM Users)
                    BEGIN
                        UPDATE Users SET [Role] = N''Admin'' WHERE Id = (SELECT TOP 1 Id FROM Users ORDER BY Id);
                    END
                ');
            IF COL_LENGTH('Users', 'Role') IS NOT NULL
               AND NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Users_Roles' AND parent_object_id = OBJECT_ID(N'Users'))
                EXEC(N'ALTER TABLE Users ADD CONSTRAINT FK_Users_Roles FOREIGN KEY ([Role]) REFERENCES Roles([Code]);');
            IF COL_LENGTH('Users', 'UpdatedUtc') IS NULL
                ALTER TABLE Users ADD UpdatedUtc DATETIME2(3) NULL;
            IF COL_LENGTH('Projects', 'IsActive') IS NULL
                ALTER TABLE Projects ADD IsActive BIT NOT NULL CONSTRAINT DF_Projects_IsActive_Rtm DEFAULT(1);
            IF COL_LENGTH('Projects', 'CreatedUtc') IS NULL
                ALTER TABLE Projects ADD CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_Projects_CreatedUtc_Rtm DEFAULT (SYSUTCDATETIME());
            IF COL_LENGTH('Projects', 'UpdatedUtc') IS NULL
                ALTER TABLE Projects ADD UpdatedUtc DATETIME2(3) NULL;

            /* Row audit: CreatedBy / UpdatedBy (INT NULL) + missing timestamps on child tables. */
            IF COL_LENGTH('Users', 'CreatedBy') IS NULL ALTER TABLE Users ADD CreatedBy INT NULL;
            IF COL_LENGTH('Users', 'UpdatedBy') IS NULL ALTER TABLE Users ADD UpdatedBy INT NULL;
            IF COL_LENGTH('Users', 'CreatedBy') IS NOT NULL
               AND NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Users_Users_CreatedBy' AND parent_object_id = OBJECT_ID(N'Users'))
                ALTER TABLE Users ADD CONSTRAINT FK_Users_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES Users(Id);
            IF COL_LENGTH('Users', 'UpdatedBy') IS NOT NULL
               AND NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Users_Users_UpdatedBy' AND parent_object_id = OBJECT_ID(N'Users'))
                ALTER TABLE Users ADD CONSTRAINT FK_Users_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES Users(Id);

            IF COL_LENGTH('Projects', 'CreatedBy') IS NULL ALTER TABLE Projects ADD CreatedBy INT NULL;
            IF COL_LENGTH('Projects', 'UpdatedBy') IS NULL ALTER TABLE Projects ADD UpdatedBy INT NULL;
            IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Projects_Users_CreatedBy' AND parent_object_id = OBJECT_ID(N'Projects'))
                AND COL_LENGTH('Projects', 'CreatedBy') IS NOT NULL
                ALTER TABLE Projects ADD CONSTRAINT FK_Projects_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES Users(Id);
            IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Projects_Users_UpdatedBy' AND parent_object_id = OBJECT_ID(N'Projects'))
                AND COL_LENGTH('Projects', 'UpdatedBy') IS NOT NULL
                ALTER TABLE Projects ADD CONSTRAINT FK_Projects_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES Users(Id);

            IF COL_LENGTH('Issues', 'CreatedBy') IS NULL ALTER TABLE Issues ADD CreatedBy INT NULL;
            IF COL_LENGTH('Issues', 'UpdatedBy') IS NULL ALTER TABLE Issues ADD UpdatedBy INT NULL;
            IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Issues_Users_CreatedBy' AND parent_object_id = OBJECT_ID(N'Issues'))
                AND COL_LENGTH('Issues', 'CreatedBy') IS NOT NULL
                ALTER TABLE Issues ADD CONSTRAINT FK_Issues_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES Users(Id);
            IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Issues_Users_UpdatedBy' AND parent_object_id = OBJECT_ID(N'Issues'))
                AND COL_LENGTH('Issues', 'UpdatedBy') IS NOT NULL
                ALTER TABLE Issues ADD CONSTRAINT FK_Issues_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES Users(Id);

            IF COL_LENGTH('IssueParentLinks', 'UpdatedUtc') IS NULL
                ALTER TABLE IssueParentLinks ADD UpdatedUtc DATETIME2(3) NULL;
            IF COL_LENGTH('IssueParentLinks', 'CreatedBy') IS NULL ALTER TABLE IssueParentLinks ADD CreatedBy INT NULL;
            IF COL_LENGTH('IssueParentLinks', 'UpdatedBy') IS NULL ALTER TABLE IssueParentLinks ADD UpdatedBy INT NULL;
            IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_IssueParentLinks_Users_CreatedBy' AND parent_object_id = OBJECT_ID(N'IssueParentLinks'))
                AND COL_LENGTH('IssueParentLinks', 'CreatedBy') IS NOT NULL
                ALTER TABLE IssueParentLinks ADD CONSTRAINT FK_IssueParentLinks_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES Users(Id);
            IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_IssueParentLinks_Users_UpdatedBy' AND parent_object_id = OBJECT_ID(N'IssueParentLinks'))
                AND COL_LENGTH('IssueParentLinks', 'UpdatedBy') IS NOT NULL
                ALTER TABLE IssueParentLinks ADD CONSTRAINT FK_IssueParentLinks_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES Users(Id);

            IF COL_LENGTH('Comments', 'UpdatedUtc') IS NULL
                ALTER TABLE Comments ADD UpdatedUtc DATETIME2(3) NULL;
            IF COL_LENGTH('Comments', 'CreatedBy') IS NULL ALTER TABLE Comments ADD CreatedBy INT NULL;
            IF COL_LENGTH('Comments', 'UpdatedBy') IS NULL ALTER TABLE Comments ADD UpdatedBy INT NULL;
            IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Comments_Users_CreatedBy' AND parent_object_id = OBJECT_ID(N'Comments'))
                AND COL_LENGTH('Comments', 'CreatedBy') IS NOT NULL
                ALTER TABLE Comments ADD CONSTRAINT FK_Comments_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES Users(Id);
            IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Comments_Users_UpdatedBy' AND parent_object_id = OBJECT_ID(N'Comments'))
                AND COL_LENGTH('Comments', 'UpdatedBy') IS NOT NULL
                ALTER TABLE Comments ADD CONSTRAINT FK_Comments_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES Users(Id);

            IF COL_LENGTH('UserSessions', 'UpdatedUtc') IS NULL
                ALTER TABLE UserSessions ADD UpdatedUtc DATETIME2(3) NULL;

            /* UpdatedUtc rule: NULL on INSERT, set only on UPDATE. */
            IF OBJECT_ID(N'Users', N'U') IS NOT NULL
            BEGIN
                DECLARE @UsersUpdatedDef sysname;
                SELECT @UsersUpdatedDef = d.name
                FROM sys.default_constraints d
                INNER JOIN sys.columns c ON d.parent_object_id = c.object_id AND d.parent_column_id = c.column_id
                WHERE c.object_id = OBJECT_ID(N'Users') AND c.name = N'UpdatedUtc';
                IF @UsersUpdatedDef IS NOT NULL
                BEGIN
                    DECLARE @DropUsersUpdatedSql NVARCHAR(400);
                    SET @DropUsersUpdatedSql = N'ALTER TABLE Users DROP CONSTRAINT [' + @UsersUpdatedDef + N']';
                    EXEC(@DropUsersUpdatedSql);
                END;
                ALTER TABLE Users ALTER COLUMN UpdatedUtc DATETIME2(3) NULL;
            END;

            IF OBJECT_ID(N'Projects', N'U') IS NOT NULL
            BEGIN
                DECLARE @ProjectsUpdatedDef sysname;
                SELECT @ProjectsUpdatedDef = d.name
                FROM sys.default_constraints d
                INNER JOIN sys.columns c ON d.parent_object_id = c.object_id AND d.parent_column_id = c.column_id
                WHERE c.object_id = OBJECT_ID(N'Projects') AND c.name = N'UpdatedUtc';
                IF @ProjectsUpdatedDef IS NOT NULL
                BEGIN
                    DECLARE @DropProjectsUpdatedSql NVARCHAR(400);
                    SET @DropProjectsUpdatedSql = N'ALTER TABLE Projects DROP CONSTRAINT [' + @ProjectsUpdatedDef + N']';
                    EXEC(@DropProjectsUpdatedSql);
                END;
                ALTER TABLE Projects ALTER COLUMN UpdatedUtc DATETIME2(3) NULL;
            END;

            IF OBJECT_ID(N'Issues', N'U') IS NOT NULL
                ALTER TABLE Issues ALTER COLUMN UpdatedUtc DATETIME2 NULL;

            IF OBJECT_ID(N'IssueParentLinks', N'U') IS NOT NULL
            BEGIN
                DECLARE @IssueParentLinksUpdatedDef sysname;
                SELECT @IssueParentLinksUpdatedDef = d.name
                FROM sys.default_constraints d
                INNER JOIN sys.columns c ON d.parent_object_id = c.object_id AND d.parent_column_id = c.column_id
                WHERE c.object_id = OBJECT_ID(N'IssueParentLinks') AND c.name = N'UpdatedUtc';
                IF @IssueParentLinksUpdatedDef IS NOT NULL
                BEGIN
                    DECLARE @DropIssueParentLinksUpdatedSql NVARCHAR(400);
                    SET @DropIssueParentLinksUpdatedSql = N'ALTER TABLE IssueParentLinks DROP CONSTRAINT [' + @IssueParentLinksUpdatedDef + N']';
                    EXEC(@DropIssueParentLinksUpdatedSql);
                END;
                ALTER TABLE IssueParentLinks ALTER COLUMN UpdatedUtc DATETIME2(3) NULL;
            END;

            IF OBJECT_ID(N'Comments', N'U') IS NOT NULL
            BEGIN
                DECLARE @CommentsUpdatedDef sysname;
                SELECT @CommentsUpdatedDef = d.name
                FROM sys.default_constraints d
                INNER JOIN sys.columns c ON d.parent_object_id = c.object_id AND d.parent_column_id = c.column_id
                WHERE c.object_id = OBJECT_ID(N'Comments') AND c.name = N'UpdatedUtc';
                IF @CommentsUpdatedDef IS NOT NULL
                BEGIN
                    DECLARE @DropCommentsUpdatedSql NVARCHAR(400);
                    SET @DropCommentsUpdatedSql = N'ALTER TABLE Comments DROP CONSTRAINT [' + @CommentsUpdatedDef + N']';
                    EXEC(@DropCommentsUpdatedSql);
                END;
                ALTER TABLE Comments ALTER COLUMN UpdatedUtc DATETIME2(3) NULL;
            END;

            IF OBJECT_ID(N'UserSessions', N'U') IS NOT NULL
            BEGIN
                DECLARE @UserSessionsUpdatedDef2 sysname;
                SELECT @UserSessionsUpdatedDef2 = d.name
                FROM sys.default_constraints d
                INNER JOIN sys.columns c ON d.parent_object_id = c.object_id AND d.parent_column_id = c.column_id
                WHERE c.object_id = OBJECT_ID(N'UserSessions') AND c.name = N'UpdatedUtc';
                IF @UserSessionsUpdatedDef2 IS NOT NULL
                BEGIN
                    DECLARE @DropUserSessionsUpdatedSql NVARCHAR(400);
                    SET @DropUserSessionsUpdatedSql = N'ALTER TABLE UserSessions DROP CONSTRAINT [' + @UserSessionsUpdatedDef2 + N']';
                    EXEC(@DropUserSessionsUpdatedSql);
                END;
                ALTER TABLE UserSessions ALTER COLUMN UpdatedUtc DATETIME2(3) NULL;
            END;
            IF COL_LENGTH('UserSessions', 'CreatedBy') IS NULL ALTER TABLE UserSessions ADD CreatedBy INT NULL;
            IF COL_LENGTH('UserSessions', 'UpdatedBy') IS NULL ALTER TABLE UserSessions ADD UpdatedBy INT NULL;
            IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_UserSessions_Users_CreatedBy' AND parent_object_id = OBJECT_ID(N'UserSessions'))
                AND COL_LENGTH('UserSessions', 'CreatedBy') IS NOT NULL
                ALTER TABLE UserSessions ADD CONSTRAINT FK_UserSessions_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES Users(Id);
            IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_UserSessions_Users_UpdatedBy' AND parent_object_id = OBJECT_ID(N'UserSessions'))
                AND COL_LENGTH('UserSessions', 'UpdatedBy') IS NOT NULL
                ALTER TABLE UserSessions ADD CONSTRAINT FK_UserSessions_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES Users(Id);

            IF OBJECT_ID(N'TR_Users_Audit', N'TR') IS NOT NULL DROP TRIGGER TR_Users_Audit;
            IF OBJECT_ID(N'TR_Projects_Audit', N'TR') IS NOT NULL DROP TRIGGER TR_Projects_Audit;
            IF OBJECT_ID(N'TR_Issues_Audit', N'TR') IS NOT NULL DROP TRIGGER TR_Issues_Audit;
            IF OBJECT_ID(N'TR_Comments_Audit', N'TR') IS NOT NULL DROP TRIGGER TR_Comments_Audit;

            EXEC(N'
                    CREATE TRIGGER TR_Users_Audit
                    ON Users
                    AFTER INSERT, UPDATE, DELETE
                    AS
                    BEGIN
                        SET NOCOUNT ON;

                        DECLARE @Events TABLE (AuditEventId BIGINT NOT NULL, EntityId INT NOT NULL, ActionType NVARCHAR(16) NOT NULL);

                        INSERT INTO AuditEvents (EntityType, EntityId, ActionType, ActorUserId, [Description], CreatedUtc, CorrelationId, IpAddress, UserAgent)
                        OUTPUT INSERTED.Id, INSERTED.EntityId, INSERTED.ActionType INTO @Events(AuditEventId, EntityId, ActionType)
                        SELECT
                            N''User'',
                            src.EntityId,
                            src.ActionType,
                            COALESCE(TRY_CONVERT(INT, SESSION_CONTEXT(N''ActorUserId'')), src.ActorUserId),
                            src.[Description],
                            SYSUTCDATETIME(),
                            TRY_CONVERT(UNIQUEIDENTIFIER, SESSION_CONTEXT(N''CorrelationId'')),
                            TRY_CONVERT(NVARCHAR(64), SESSION_CONTEXT(N''IpAddress'')),
                            TRY_CONVERT(NVARCHAR(256), SESSION_CONTEXT(N''UserAgent''))
                        FROM
                        (
                            SELECT i.Id AS EntityId, N''Create'' AS ActionType, N''User created.'' AS [Description], i.CreatedBy AS ActorUserId
                            FROM inserted i
                            LEFT JOIN deleted d ON d.Id = i.Id
                            WHERE d.Id IS NULL
                            UNION ALL
                            SELECT d.Id AS EntityId, N''Delete'' AS ActionType, N''User deleted.'' AS [Description], d.UpdatedBy AS ActorUserId
                            FROM deleted d
                            LEFT JOIN inserted i ON i.Id = d.Id
                            WHERE i.Id IS NULL
                            UNION ALL
                            SELECT i.Id AS EntityId, N''Update'' AS ActionType, N''User updated.'' AS [Description], i.UpdatedBy AS ActorUserId
                            FROM inserted i
                            INNER JOIN deleted d ON d.Id = i.Id
                        ) src;

                        INSERT INTO AuditEvents (EntityType, EntityId, ActionType, ActorUserId, [Description], CreatedUtc, FieldName, OldValue, NewValue, CorrelationId, IpAddress, UserAgent)
                        SELECT
                            N''User'',
                            e.EntityId,
                            e.ActionType,
                            COALESCE(TRY_CONVERT(INT, SESSION_CONTEXT(N''ActorUserId'')), i.UpdatedBy),
                            N''User fields changed.'',
                            SYSUTCDATETIME(),
                            x.FieldName,
                            x.OldValue,
                            x.NewValue,
                            TRY_CONVERT(UNIQUEIDENTIFIER, SESSION_CONTEXT(N''CorrelationId'')),
                            TRY_CONVERT(NVARCHAR(64), SESSION_CONTEXT(N''IpAddress'')),
                            TRY_CONVERT(NVARCHAR(256), SESSION_CONTEXT(N''UserAgent''))
                        FROM inserted i
                        INNER JOIN deleted d ON d.Id = i.Id
                        INNER JOIN @Events e ON e.EntityId = i.Id AND e.ActionType = N''Update''
                        CROSS APPLY
                        (
                            VALUES
                                (N''FirstName'', CONVERT(NVARCHAR(MAX), d.FirstName), CONVERT(NVARCHAR(MAX), i.FirstName)),
                                (N''LastName'', CONVERT(NVARCHAR(MAX), d.LastName), CONVERT(NVARCHAR(MAX), i.LastName)),
                                (N''Designation'', CONVERT(NVARCHAR(MAX), d.Designation), CONVERT(NVARCHAR(MAX), i.Designation)),
                                (N''Email'', CONVERT(NVARCHAR(MAX), d.Email), CONVERT(NVARCHAR(MAX), i.Email)),
                                (N''PasswordHash'', CONVERT(NVARCHAR(MAX), d.PasswordHash), CONVERT(NVARCHAR(MAX), i.PasswordHash)),
                                (N''IsActive'', CONVERT(NVARCHAR(MAX), d.IsActive), CONVERT(NVARCHAR(MAX), i.IsActive)),
                                (N''CreatedBy'', CONVERT(NVARCHAR(MAX), d.CreatedBy), CONVERT(NVARCHAR(MAX), i.CreatedBy)),
                                (N''UpdatedBy'', CONVERT(NVARCHAR(MAX), d.UpdatedBy), CONVERT(NVARCHAR(MAX), i.UpdatedBy)),
                                (N''CreatedUtc'', CONVERT(NVARCHAR(MAX), d.CreatedUtc, 127), CONVERT(NVARCHAR(MAX), i.CreatedUtc, 127)),
                                (N''UpdatedUtc'', CONVERT(NVARCHAR(MAX), d.UpdatedUtc, 127), CONVERT(NVARCHAR(MAX), i.UpdatedUtc, 127))
                        ) x(FieldName, OldValue, NewValue)
                        WHERE ISNULL(x.OldValue, N'''') <> ISNULL(x.NewValue, N'''');
                    END;
                ');

            EXEC(N'
                    CREATE TRIGGER TR_Projects_Audit
                    ON Projects
                    AFTER INSERT, UPDATE, DELETE
                    AS
                    BEGIN
                        SET NOCOUNT ON;

                        DECLARE @Events TABLE (AuditEventId BIGINT NOT NULL, EntityId INT NOT NULL, ActionType NVARCHAR(16) NOT NULL);

                        INSERT INTO AuditEvents (EntityType, EntityId, ActionType, ActorUserId, [Description], CreatedUtc, CorrelationId, IpAddress, UserAgent)
                        OUTPUT INSERTED.Id, INSERTED.EntityId, INSERTED.ActionType INTO @Events(AuditEventId, EntityId, ActionType)
                        SELECT
                            N''Project'',
                            src.EntityId,
                            src.ActionType,
                            COALESCE(TRY_CONVERT(INT, SESSION_CONTEXT(N''ActorUserId'')), src.ActorUserId),
                            src.[Description],
                            SYSUTCDATETIME(),
                            TRY_CONVERT(UNIQUEIDENTIFIER, SESSION_CONTEXT(N''CorrelationId'')),
                            TRY_CONVERT(NVARCHAR(64), SESSION_CONTEXT(N''IpAddress'')),
                            TRY_CONVERT(NVARCHAR(256), SESSION_CONTEXT(N''UserAgent''))
                        FROM
                        (
                            SELECT i.Id AS EntityId, N''Create'' AS ActionType, N''Project created.'' AS [Description], i.CreatedBy AS ActorUserId
                            FROM inserted i
                            LEFT JOIN deleted d ON d.Id = i.Id
                            WHERE d.Id IS NULL
                            UNION ALL
                            SELECT d.Id AS EntityId, N''Delete'' AS ActionType, N''Project deleted.'' AS [Description], d.UpdatedBy AS ActorUserId
                            FROM deleted d
                            LEFT JOIN inserted i ON i.Id = d.Id
                            WHERE i.Id IS NULL
                            UNION ALL
                            SELECT i.Id AS EntityId, N''Update'' AS ActionType, N''Project updated.'' AS [Description], i.UpdatedBy AS ActorUserId
                            FROM inserted i
                            INNER JOIN deleted d ON d.Id = i.Id
                        ) src;

                        INSERT INTO AuditEvents (EntityType, EntityId, ActionType, ActorUserId, [Description], CreatedUtc, FieldName, OldValue, NewValue, CorrelationId, IpAddress, UserAgent)
                        SELECT
                            N''Project'',
                            e.EntityId,
                            e.ActionType,
                            COALESCE(TRY_CONVERT(INT, SESSION_CONTEXT(N''ActorUserId'')), i.UpdatedBy),
                            N''Project fields changed.'',
                            SYSUTCDATETIME(),
                            x.FieldName,
                            x.OldValue,
                            x.NewValue,
                            TRY_CONVERT(UNIQUEIDENTIFIER, SESSION_CONTEXT(N''CorrelationId'')),
                            TRY_CONVERT(NVARCHAR(64), SESSION_CONTEXT(N''IpAddress'')),
                            TRY_CONVERT(NVARCHAR(256), SESSION_CONTEXT(N''UserAgent''))
                        FROM inserted i
                        INNER JOIN deleted d ON d.Id = i.Id
                        INNER JOIN @Events e ON e.EntityId = i.Id AND e.ActionType = N''Update''
                        CROSS APPLY
                        (
                            VALUES
                                (N''Key'', CONVERT(NVARCHAR(MAX), d.[Key]), CONVERT(NVARCHAR(MAX), i.[Key])),
                                (N''Name'', CONVERT(NVARCHAR(MAX), d.[Name]), CONVERT(NVARCHAR(MAX), i.[Name])),
                                (N''Description'', CONVERT(NVARCHAR(MAX), d.[Description]), CONVERT(NVARCHAR(MAX), i.[Description])),
                                (N''LeadUserId'', CONVERT(NVARCHAR(MAX), d.LeadUserId), CONVERT(NVARCHAR(MAX), i.LeadUserId)),
                                (N''IsActive'', CONVERT(NVARCHAR(MAX), d.IsActive), CONVERT(NVARCHAR(MAX), i.IsActive)),
                                (N''CreatedBy'', CONVERT(NVARCHAR(MAX), d.CreatedBy), CONVERT(NVARCHAR(MAX), i.CreatedBy)),
                                (N''UpdatedBy'', CONVERT(NVARCHAR(MAX), d.UpdatedBy), CONVERT(NVARCHAR(MAX), i.UpdatedBy)),
                                (N''CreatedUtc'', CONVERT(NVARCHAR(MAX), d.CreatedUtc, 127), CONVERT(NVARCHAR(MAX), i.CreatedUtc, 127)),
                                (N''UpdatedUtc'', CONVERT(NVARCHAR(MAX), d.UpdatedUtc, 127), CONVERT(NVARCHAR(MAX), i.UpdatedUtc, 127))
                        ) x(FieldName, OldValue, NewValue)
                        WHERE ISNULL(x.OldValue, N'''') <> ISNULL(x.NewValue, N'''');
                    END;
                ');

            EXEC(N'
                    CREATE TRIGGER TR_Issues_Audit
                    ON Issues
                    AFTER INSERT, UPDATE, DELETE
                    AS
                    BEGIN
                        SET NOCOUNT ON;

                        DECLARE @Events TABLE (AuditEventId BIGINT NOT NULL, EntityId INT NOT NULL, ActionType NVARCHAR(16) NOT NULL);

                        INSERT INTO AuditEvents (EntityType, EntityId, ActionType, ActorUserId, [Description], CreatedUtc, CorrelationId, IpAddress, UserAgent)
                        OUTPUT INSERTED.Id, INSERTED.EntityId, INSERTED.ActionType INTO @Events(AuditEventId, EntityId, ActionType)
                        SELECT
                            N''Issue'',
                            src.EntityId,
                            src.ActionType,
                            COALESCE(TRY_CONVERT(INT, SESSION_CONTEXT(N''ActorUserId'')), src.ActorUserId),
                            src.[Description],
                            SYSUTCDATETIME(),
                            TRY_CONVERT(UNIQUEIDENTIFIER, SESSION_CONTEXT(N''CorrelationId'')),
                            TRY_CONVERT(NVARCHAR(64), SESSION_CONTEXT(N''IpAddress'')),
                            TRY_CONVERT(NVARCHAR(256), SESSION_CONTEXT(N''UserAgent''))
                        FROM
                        (
                            SELECT i.Id AS EntityId, N''Create'' AS ActionType, N''Issue created.'' AS [Description], i.CreatedBy AS ActorUserId
                            FROM inserted i
                            LEFT JOIN deleted d ON d.Id = i.Id
                            WHERE d.Id IS NULL
                            UNION ALL
                            SELECT d.Id AS EntityId, N''Delete'' AS ActionType, N''Issue deleted.'' AS [Description], d.UpdatedBy AS ActorUserId
                            FROM deleted d
                            LEFT JOIN inserted i ON i.Id = d.Id
                            WHERE i.Id IS NULL
                            UNION ALL
                            SELECT
                                i.Id AS EntityId,
                                CASE WHEN ISNULL(d.[Status], N'''') <> ISNULL(i.[Status], N'''') THEN N''StatusChange'' ELSE N''Update'' END AS ActionType,
                                CASE WHEN ISNULL(d.[Status], N'''') <> ISNULL(i.[Status], N'''') THEN N''Issue status changed.'' ELSE N''Issue updated.'' END AS [Description],
                                i.UpdatedBy AS ActorUserId
                            FROM inserted i
                            INNER JOIN deleted d ON d.Id = i.Id
                        ) src;

                        INSERT INTO AuditEvents (EntityType, EntityId, ActionType, ActorUserId, [Description], CreatedUtc, FieldName, OldValue, NewValue, CorrelationId, IpAddress, UserAgent)
                        SELECT
                            N''Issue'',
                            e.EntityId,
                            e.ActionType,
                            COALESCE(TRY_CONVERT(INT, SESSION_CONTEXT(N''ActorUserId'')), i.UpdatedBy),
                            N''Issue fields changed.'',
                            SYSUTCDATETIME(),
                            x.FieldName,
                            x.OldValue,
                            x.NewValue,
                            TRY_CONVERT(UNIQUEIDENTIFIER, SESSION_CONTEXT(N''CorrelationId'')),
                            TRY_CONVERT(NVARCHAR(64), SESSION_CONTEXT(N''IpAddress'')),
                            TRY_CONVERT(NVARCHAR(256), SESSION_CONTEXT(N''UserAgent''))
                        FROM inserted i
                        INNER JOIN deleted d ON d.Id = i.Id
                        INNER JOIN @Events e ON e.EntityId = i.Id AND e.ActionType IN (N''Update'', N''StatusChange'')
                        CROSS APPLY
                        (
                            VALUES
                                (N''ProjectId'', CONVERT(NVARCHAR(MAX), d.ProjectId), CONVERT(NVARCHAR(MAX), i.ProjectId)),
                                (N''IssueKey'', CONVERT(NVARCHAR(MAX), d.IssueKey), CONVERT(NVARCHAR(MAX), i.IssueKey)),
                                (N''Title'', CONVERT(NVARCHAR(MAX), d.Title), CONVERT(NVARCHAR(MAX), i.Title)),
                                (N''Summary'', CONVERT(NVARCHAR(MAX), d.Summary), CONVERT(NVARCHAR(MAX), i.Summary)),
                                (N''Description'', CONVERT(NVARCHAR(MAX), d.[Description]), CONVERT(NVARCHAR(MAX), i.[Description])),
                                (N''IssueType'', CONVERT(NVARCHAR(MAX), d.IssueType), CONVERT(NVARCHAR(MAX), i.IssueType)),
                                (N''Priority'', CONVERT(NVARCHAR(MAX), d.Priority), CONVERT(NVARCHAR(MAX), i.Priority)),
                                (N''Status'', CONVERT(NVARCHAR(MAX), d.[Status]), CONVERT(NVARCHAR(MAX), i.[Status])),
                                (N''AssigneeUserId'', CONVERT(NVARCHAR(MAX), d.AssigneeUserId), CONVERT(NVARCHAR(MAX), i.AssigneeUserId)),
                                (N''ReporterUserId'', CONVERT(NVARCHAR(MAX), d.ReporterUserId), CONVERT(NVARCHAR(MAX), i.ReporterUserId)),
                                (N''StoryPoints'', CONVERT(NVARCHAR(MAX), d.StoryPoints), CONVERT(NVARCHAR(MAX), i.StoryPoints)),
                                (N''CreatedBy'', CONVERT(NVARCHAR(MAX), d.CreatedBy), CONVERT(NVARCHAR(MAX), i.CreatedBy)),
                                (N''UpdatedBy'', CONVERT(NVARCHAR(MAX), d.UpdatedBy), CONVERT(NVARCHAR(MAX), i.UpdatedBy)),
                                (N''CreatedUtc'', CONVERT(NVARCHAR(MAX), d.CreatedUtc, 127), CONVERT(NVARCHAR(MAX), i.CreatedUtc, 127)),
                                (N''UpdatedUtc'', CONVERT(NVARCHAR(MAX), d.UpdatedUtc, 127), CONVERT(NVARCHAR(MAX), i.UpdatedUtc, 127))
                        ) x(FieldName, OldValue, NewValue)
                        WHERE ISNULL(x.OldValue, N'''') <> ISNULL(x.NewValue, N'''');
                    END;
                ');

            EXEC(N'
                    CREATE TRIGGER TR_Comments_Audit
                    ON Comments
                    AFTER INSERT, UPDATE, DELETE
                    AS
                    BEGIN
                        SET NOCOUNT ON;

                        DECLARE @Events TABLE (AuditEventId BIGINT NOT NULL, EntityId INT NOT NULL, ActionType NVARCHAR(16) NOT NULL);

                        INSERT INTO AuditEvents (EntityType, EntityId, ActionType, ActorUserId, [Description], CreatedUtc, CorrelationId, IpAddress, UserAgent)
                        OUTPUT INSERTED.Id, INSERTED.EntityId, INSERTED.ActionType INTO @Events(AuditEventId, EntityId, ActionType)
                        SELECT
                            N''Comment'',
                            src.EntityId,
                            src.ActionType,
                            COALESCE(TRY_CONVERT(INT, SESSION_CONTEXT(N''ActorUserId'')), src.ActorUserId),
                            src.[Description],
                            SYSUTCDATETIME(),
                            TRY_CONVERT(UNIQUEIDENTIFIER, SESSION_CONTEXT(N''CorrelationId'')),
                            TRY_CONVERT(NVARCHAR(64), SESSION_CONTEXT(N''IpAddress'')),
                            TRY_CONVERT(NVARCHAR(256), SESSION_CONTEXT(N''UserAgent''))
                        FROM
                        (
                            SELECT i.Id AS EntityId, N''Create'' AS ActionType, N''Comment created.'' AS [Description], i.CreatedBy AS ActorUserId
                            FROM inserted i
                            LEFT JOIN deleted d ON d.Id = i.Id
                            WHERE d.Id IS NULL
                            UNION ALL
                            SELECT d.Id AS EntityId, N''Delete'' AS ActionType, N''Comment deleted.'' AS [Description], d.UpdatedBy AS ActorUserId
                            FROM deleted d
                            LEFT JOIN inserted i ON i.Id = d.Id
                            WHERE i.Id IS NULL
                            UNION ALL
                            SELECT i.Id AS EntityId, N''Update'' AS ActionType, N''Comment updated.'' AS [Description], i.UpdatedBy AS ActorUserId
                            FROM inserted i
                            INNER JOIN deleted d ON d.Id = i.Id
                        ) src;

                        INSERT INTO AuditEvents (EntityType, EntityId, ActionType, ActorUserId, [Description], CreatedUtc, FieldName, OldValue, NewValue, CorrelationId, IpAddress, UserAgent)
                        SELECT
                            N''Comment'',
                            e.EntityId,
                            e.ActionType,
                            COALESCE(TRY_CONVERT(INT, SESSION_CONTEXT(N''ActorUserId'')), i.UpdatedBy),
                            N''Comment fields changed.'',
                            SYSUTCDATETIME(),
                            x.FieldName,
                            x.OldValue,
                            x.NewValue,
                            TRY_CONVERT(UNIQUEIDENTIFIER, SESSION_CONTEXT(N''CorrelationId'')),
                            TRY_CONVERT(NVARCHAR(64), SESSION_CONTEXT(N''IpAddress'')),
                            TRY_CONVERT(NVARCHAR(256), SESSION_CONTEXT(N''UserAgent''))
                        FROM inserted i
                        INNER JOIN deleted d ON d.Id = i.Id
                        INNER JOIN @Events e ON e.EntityId = i.Id AND e.ActionType = N''Update''
                        CROSS APPLY
                        (
                            VALUES
                                (N''IssueId'', CONVERT(NVARCHAR(MAX), d.IssueId), CONVERT(NVARCHAR(MAX), i.IssueId)),
                                (N''AuthorUserId'', CONVERT(NVARCHAR(MAX), d.AuthorUserId), CONVERT(NVARCHAR(MAX), i.AuthorUserId)),
                                (N''Body'', CONVERT(NVARCHAR(MAX), d.Body), CONVERT(NVARCHAR(MAX), i.Body)),
                                (N''CreatedBy'', CONVERT(NVARCHAR(MAX), d.CreatedBy), CONVERT(NVARCHAR(MAX), i.CreatedBy)),
                                (N''UpdatedBy'', CONVERT(NVARCHAR(MAX), d.UpdatedBy), CONVERT(NVARCHAR(MAX), i.UpdatedBy)),
                                (N''CreatedUtc'', CONVERT(NVARCHAR(MAX), d.CreatedUtc, 127), CONVERT(NVARCHAR(MAX), i.CreatedUtc, 127)),
                                (N''UpdatedUtc'', CONVERT(NVARCHAR(MAX), d.UpdatedUtc, 127), CONVERT(NVARCHAR(MAX), i.UpdatedUtc, 127))
                        ) x(FieldName, OldValue, NewValue)
                        WHERE ISNULL(x.OldValue, N'''') <> ISNULL(x.NewValue, N'''');
                    END;
                ');
            """;

        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task SeedAsync(SqlConnection connection)
    {
        const string adminExistsSql = "SELECT COUNT(*) FROM Users WHERE Email = @Email;";
        await using var countCommand = new SqlCommand(adminExistsSql, connection);
        countCommand.Parameters.AddWithValue("@Email", "admin@contecglobal.com");
        if (Convert.ToInt32(await countCommand.ExecuteScalarAsync()) > 0)
        {
            return;
        }

        _logger.LogInformation("Seeding WorkOps baseline admin user.");
        var hash = BCrypt.Net.BCrypt.HashPassword("Test@123");

        const string userSql = """
            INSERT INTO Users (FirstName, LastName, Designation, Email, PasswordHash, [Role], OrgId, CreatedUtc, UpdatedUtc)
            VALUES (@FirstName, @LastName, @Designation, @Email, @PasswordHash, @Role, 1, SYSUTCDATETIME(), NULL);
            """;
        await using (var command = new SqlCommand(userSql, connection))
        {
            command.Parameters.AddWithValue("@FirstName", "Admin");
            command.Parameters.AddWithValue("@LastName", "Admin");
            command.Parameters.AddWithValue("@Designation", "Administrator");
            command.Parameters.AddWithValue("@Email", "admin@contecglobal.com");
            command.Parameters.AddWithValue("@PasswordHash", hash);
            command.Parameters.AddWithValue("@Role", UserRoles.Admin);
            await command.ExecuteNonQueryAsync();
        }

        const string selfAuditUsers = """
            UPDATE u
            SET u.CreatedBy = u.Id, u.UpdatedBy = u.Id
            FROM Users u
            WHERE u.Email = @Email AND u.CreatedBy IS NULL;
            """;
        await using var selfCmd = new SqlCommand(selfAuditUsers, connection);
        selfCmd.Parameters.AddWithValue("@Email", "admin@contecglobal.com");
        await selfCmd.ExecuteNonQueryAsync();
    }

    private async Task<string?> VerifyParentIssueTypeAsync(
        int projectId,
        int parentIssueId,
        string expectedParentType,
        string typeOrProjectMismatchMessage)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        const string sql = "SELECT ProjectId, IssueType FROM Issues WHERE Id = @Id;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Id", parentIssueId);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return "The selected parent issue was not found.";
        }

        var pProj = reader.GetInt32(0);
        var pType = reader.GetString(1);
        if (pProj != projectId)
        {
            return "The parent must belong to the same project as this issue.";
        }

        if (!string.Equals(pType, expectedParentType, StringComparison.Ordinal))
        {
            return typeOrProjectMismatchMessage;
        }

        return null;
    }

    private async Task<string?> ValidateChildDateRangeAgainstParentAsync(int parentIssueId, DateTime? childStartDate, DateTime? childEndDate)
    {
        if (!childStartDate.HasValue && !childEndDate.HasValue)
        {
            return null;
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        const string sql = "SELECT StartDate, EndDate FROM Issues WHERE Id = @Id;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Id", parentIssueId);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return "The selected parent issue was not found.";
        }

        var parentStart = reader.IsDBNull(0) ? (DateTime?)null : reader.GetDateTime(0);
        var parentEnd = reader.IsDBNull(1) ? (DateTime?)null : reader.GetDateTime(1);
        var start = childStartDate?.Date;
        var end = childEndDate?.Date;

        if (parentStart.HasValue && start.HasValue && start.Value < parentStart.Value.Date)
        {
            return "Start date cannot be earlier than the linked parent item's start date.";
        }

        if (parentStart.HasValue && end.HasValue && end.Value < parentStart.Value.Date)
        {
            return "End date cannot be earlier than the linked parent item's start date.";
        }

        if (parentEnd.HasValue && start.HasValue && start.Value > parentEnd.Value.Date)
        {
            return "Start date cannot be later than the linked parent item's end date.";
        }

        if (parentEnd.HasValue && end.HasValue && end.Value > parentEnd.Value.Date)
        {
            return "End date cannot be later than the linked parent item's end date.";
        }

        return null;
    }

    private static async Task<int?> GetParentIssueIdForChildAsync(SqlConnection connection, SqlTransaction transaction, int childIssueId)
    {
        const string sql = """
            SELECT ParentIssueId
            FROM IssueParentLinks
            WHERE ChildIssueId = @ChildIssueId;
            """;

        await using var command = new SqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("@ChildIssueId", childIssueId);
        var result = await command.ExecuteScalarAsync();
        if (result is null or DBNull)
        {
            return null;
        }

        return Convert.ToInt32(result);
    }

    private static ProjectWorkflowConfig NormalizeWorkflowConfig(ProjectWorkflowConfig? config)
    {
        var fallback = ProjectWorkflowConfig.CreateDefault();
        if (config is null)
        {
            return fallback;
        }

        static int? NormalizePos(int? value)
        {
            if (!value.HasValue)
            {
                return null;
            }

            // Keep designer coordinates within a reasonable range to avoid runaway layouts.
            if (value.Value < 0 || value.Value > 6000)
            {
                return null;
            }

            return value.Value;
        }

        var statuses = config.Statuses
            .Where(s => !string.IsNullOrWhiteSpace(s.Key) && !string.IsNullOrWhiteSpace(s.Label))
            .Select(s => new WorkflowStatusNode
            {
                Key = s.Key.Trim(),
                Label = s.Label.Trim(),
                Category = string.IsNullOrWhiteSpace(s.Category) ? "todo" : s.Category.Trim().ToLowerInvariant(),
                X = NormalizePos(s.X),
                Y = NormalizePos(s.Y)
            })
            .GroupBy(s => s.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Take(20)
            .ToList();

        if (statuses.Count < 2)
        {
            statuses = fallback.Statuses;
        }

        var statusKeys = statuses.Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var transitions = config.Transitions
            .Where(t =>
                !string.IsNullOrWhiteSpace(t.Id) &&
                !string.IsNullOrWhiteSpace(t.Name) &&
                !string.IsNullOrWhiteSpace(t.FromStatusKey) &&
                !string.IsNullOrWhiteSpace(t.ToStatusKey))
            .Select(t => new WorkflowTransitionEdge
            {
                Id = t.Id.Trim(),
                Name = t.Name.Trim(),
                FromStatusKey = t.FromStatusKey.Trim(),
                ToStatusKey = t.ToStatusKey.Trim(),
                RulesSummary = string.IsNullOrWhiteSpace(t.RulesSummary) ? null : t.RulesSummary.Trim()
            })
            .Where(t => statusKeys.Contains(t.FromStatusKey) && statusKeys.Contains(t.ToStatusKey))
            .GroupBy(t => t.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Take(50)
            .ToList();

        if (transitions.Count == 0)
        {
            transitions = fallback.Transitions;
        }

        // Ensure every status has a layout coordinate so the designer can always render nodes.
        for (var index = 0; index < statuses.Count; index++)
        {
            if (statuses[index].X.HasValue && statuses[index].Y.HasValue)
            {
                continue;
            }

            var x = 120 + (index * 240);
            var y = 180 + ((index / 4) * 180);
            statuses[index].X ??= x;
            statuses[index].Y ??= y;
        }

        return new ProjectWorkflowConfig
        {
            Statuses = statuses,
            Transitions = transitions
        };
    }

    private static string NormalizeDeliveryModel(string? deliveryModel)
    {
        var token = (deliveryModel ?? string.Empty).Trim();
        if (DeliveryModelExtensions.AllTokens.Contains(token, StringComparer.Ordinal))
        {
            return token;
        }

        return DeliveryModelExtensions.Kanban;
    }

    private static async Task<int?> TryGetUserIdByDisplayNameAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        string displayName)
    {
        var name = displayName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        const string sql = """
            SELECT TOP (1) Id
            FROM Users
            WHERE IsActive = 1
              AND LOWER(LTRIM(RTRIM(CONCAT(FirstName, N' ', LastName)))) = LOWER(@DisplayName);
            """;

        await using var command = transaction is null
            ? new SqlCommand(sql, connection)
            : new SqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("@DisplayName", name);
        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? null : Convert.ToInt32(result);
    }

    private static async Task<int> ResolveUserIdByDisplayNameAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        string displayName,
        string fieldLabel)
    {
        var userId = await TryGetUserIdByDisplayNameAsync(connection, transaction, displayName);
        if (userId is int id && id > 0)
        {
            return id;
        }

        throw new InvalidOperationException(
            $"No user found for {fieldLabel} \"{displayName.Trim()}\". Choose a name from the suggestions.");
    }

    private async Task<int> ResolveProjectAssigneeUserIdAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        int projectId,
        string displayName)
    {
        var userId = await TryGetUserIdByDisplayNameAsync(connection, transaction, displayName);
        if (userId is not int id || id <= 0)
        {
            throw new InvalidOperationException(
                $"No user found for assignee \"{displayName.Trim()}\". Choose a name from the suggestions.");
        }

        var allowed = await GetProjectAssignableTeamUserIdsAsync(projectId);
        if (!allowed.Contains(id))
        {
            throw new InvalidOperationException(
                $"\"{displayName.Trim()}\" is not an assignable member of this project. Choose someone from the suggestions.");
        }

        return id;
    }

    private static async Task<int?> GetIssueProjectIdAsync(SqlConnection connection, SqlTransaction? transaction, int issueId)
    {
        const string sql = "SELECT ProjectId FROM Issues WHERE Id = @Id;";
        await using var command = transaction is null
            ? new SqlCommand(sql, connection)
            : new SqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("@Id", issueId);
        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? null : Convert.ToInt32(result);
    }
}
