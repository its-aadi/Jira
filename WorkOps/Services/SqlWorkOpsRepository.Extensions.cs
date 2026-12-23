using System.Data;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using WorkOps.Models;
using Microsoft.Data.SqlClient;

namespace WorkOps.Services;

public sealed partial class SqlWorkOpsRepository
{
    private static readonly HttpClient WebhookHttpClient = new();

    private static async Task EnsureExtendedSchemaAsync(SqlConnection connection)
    {
        const string sql = """
            IF COL_LENGTH('dbo.Users', 'EmailNotificationsEnabled') IS NULL
                ALTER TABLE dbo.Users ADD EmailNotificationsEnabled BIT NOT NULL CONSTRAINT DF_Users_EmailNotificationsEnabled DEFAULT (1);
            IF COL_LENGTH('dbo.Users', 'TotpSecret') IS NULL
                ALTER TABLE dbo.Users ADD TotpSecret NVARCHAR(128) NULL;
            IF COL_LENGTH('dbo.Users', 'BackupCodesJson') IS NULL
                ALTER TABLE dbo.Users ADD BackupCodesJson NVARCHAR(MAX) NULL;

            IF OBJECT_ID(N'dbo.Sprints', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.Sprints
                (
                    Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                    ProjectId INT NOT NULL,
                    Name NVARCHAR(120) NOT NULL,
                    Goal NVARCHAR(400) NOT NULL CONSTRAINT DF_Sprints_Goal DEFAULT (N''),
                    StartDate DATE NOT NULL,
                    EndDate DATE NOT NULL,
                    Status NVARCHAR(24) NOT NULL CONSTRAINT DF_Sprints_Status DEFAULT (N'Planned'),
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_Sprints_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    UpdatedUtc DATETIME2(3) NULL,
                    CONSTRAINT FK_Sprints_Projects FOREIGN KEY (ProjectId) REFERENCES dbo.Projects(Id) ON DELETE CASCADE,
                    CONSTRAINT CK_Sprints_Status CHECK (Status IN (N'Planned', N'Active', N'Closed'))
                );
                CREATE INDEX IX_Sprints_Project_Status ON dbo.Sprints(ProjectId, Status);
            END;

            IF COL_LENGTH('dbo.Issues', 'SprintId') IS NULL
                ALTER TABLE dbo.Issues ADD SprintId INT NULL;
            IF COL_LENGTH('dbo.Issues', 'IsArchived') IS NULL
                ALTER TABLE dbo.Issues ADD IsArchived BIT NOT NULL CONSTRAINT DF_Issues_IsArchived DEFAULT (0);
            IF COL_LENGTH('dbo.Issues', 'ArchivedUtc') IS NULL
                ALTER TABLE dbo.Issues ADD ArchivedUtc DATETIME2(3) NULL;
            IF NOT EXISTS (
                SELECT 1 FROM sys.foreign_keys
                WHERE name = N'FK_Issues_Sprints' AND parent_object_id = OBJECT_ID(N'dbo.Issues'))
               AND COL_LENGTH('dbo.Issues', 'SprintId') IS NOT NULL
                ALTER TABLE dbo.Issues ADD CONSTRAINT FK_Issues_Sprints FOREIGN KEY (SprintId) REFERENCES dbo.Sprints(Id);

            IF COL_LENGTH('dbo.Comments', 'IsDeleted') IS NULL
                ALTER TABLE dbo.Comments ADD IsDeleted BIT NOT NULL CONSTRAINT DF_Comments_IsDeleted DEFAULT (0);

            IF OBJECT_ID(N'dbo.IssueLinks', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.IssueLinks
                (
                    Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                    SourceIssueId INT NOT NULL,
                    TargetIssueId INT NOT NULL,
                    LinkType NVARCHAR(32) NOT NULL,
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_IssueLinks_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT FK_IssueLinks_Source FOREIGN KEY (SourceIssueId) REFERENCES dbo.Issues(Id) ON DELETE CASCADE,
                    CONSTRAINT FK_IssueLinks_Target FOREIGN KEY (TargetIssueId) REFERENCES dbo.Issues(Id),
                    CONSTRAINT UX_IssueLinks UNIQUE (SourceIssueId, TargetIssueId, LinkType)
                );
            END;

            IF OBJECT_ID(N'dbo.Labels', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.Labels
                (
                    Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                    ProjectId INT NOT NULL,
                    Name NVARCHAR(64) NOT NULL,
                    Color NVARCHAR(16) NOT NULL CONSTRAINT DF_Labels_Color DEFAULT (N'#6B778C'),
                    CONSTRAINT FK_Labels_Projects FOREIGN KEY (ProjectId) REFERENCES dbo.Projects(Id) ON DELETE CASCADE,
                    CONSTRAINT UX_Labels_Project_Name UNIQUE (ProjectId, Name)
                );
            END;

            IF OBJECT_ID(N'dbo.IssueLabels', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.IssueLabels
                (
                    IssueId INT NOT NULL,
                    LabelId INT NOT NULL,
                    CONSTRAINT PK_IssueLabels PRIMARY KEY (IssueId, LabelId),
                    CONSTRAINT FK_IssueLabels_Issues FOREIGN KEY (IssueId) REFERENCES dbo.Issues(Id) ON DELETE CASCADE,
                    CONSTRAINT FK_IssueLabels_Labels FOREIGN KEY (LabelId) REFERENCES dbo.Labels(Id) ON DELETE CASCADE
                );
            END;

            IF OBJECT_ID(N'dbo.Components', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.Components
                (
                    Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                    ProjectId INT NOT NULL,
                    Name NVARCHAR(120) NOT NULL,
                    Description NVARCHAR(400) NOT NULL CONSTRAINT DF_Components_Description DEFAULT (N''),
                    CONSTRAINT FK_Components_Projects FOREIGN KEY (ProjectId) REFERENCES dbo.Projects(Id) ON DELETE CASCADE,
                    CONSTRAINT UX_Components_Project_Name UNIQUE (ProjectId, Name)
                );
            END;

            IF OBJECT_ID(N'dbo.IssueComponents', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.IssueComponents
                (
                    IssueId INT NOT NULL,
                    ComponentId INT NOT NULL,
                    CONSTRAINT PK_IssueComponents PRIMARY KEY (IssueId, ComponentId),
                    CONSTRAINT FK_IssueComponents_Issues FOREIGN KEY (IssueId) REFERENCES dbo.Issues(Id) ON DELETE CASCADE,
                    CONSTRAINT FK_IssueComponents_Components FOREIGN KEY (ComponentId) REFERENCES dbo.Components(Id) ON DELETE CASCADE
                );
            END;

            IF OBJECT_ID(N'dbo.Versions', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.Versions
                (
                    Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                    ProjectId INT NOT NULL,
                    Name NVARCHAR(120) NOT NULL,
                    ReleaseDate DATE NULL,
                    IsReleased BIT NOT NULL CONSTRAINT DF_Versions_IsReleased DEFAULT (0),
                    CONSTRAINT FK_Versions_Projects FOREIGN KEY (ProjectId) REFERENCES dbo.Projects(Id) ON DELETE CASCADE,
                    CONSTRAINT UX_Versions_Project_Name UNIQUE (ProjectId, Name)
                );
            END;

            IF OBJECT_ID(N'dbo.IssueFixVersions', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.IssueFixVersions
                (
                    IssueId INT NOT NULL,
                    VersionId INT NOT NULL,
                    CONSTRAINT PK_IssueFixVersions PRIMARY KEY (IssueId, VersionId),
                    CONSTRAINT FK_IssueFixVersions_Issues FOREIGN KEY (IssueId) REFERENCES dbo.Issues(Id) ON DELETE CASCADE,
                    CONSTRAINT FK_IssueFixVersions_Versions FOREIGN KEY (VersionId) REFERENCES dbo.Versions(Id) ON DELETE CASCADE
                );
            END;

            IF OBJECT_ID(N'dbo.IssueWatchers', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.IssueWatchers
                (
                    IssueId INT NOT NULL,
                    UserId INT NOT NULL,
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_IssueWatchers_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT PK_IssueWatchers PRIMARY KEY (IssueId, UserId),
                    CONSTRAINT FK_IssueWatchers_Issues FOREIGN KEY (IssueId) REFERENCES dbo.Issues(Id) ON DELETE CASCADE,
                    CONSTRAINT FK_IssueWatchers_Users FOREIGN KEY (UserId) REFERENCES dbo.Users(Id) ON DELETE CASCADE
                );
            END;

            IF OBJECT_ID(N'dbo.SavedFilters', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.SavedFilters
                (
                    Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                    UserId INT NOT NULL,
                    ProjectId INT NULL,
                    Name NVARCHAR(120) NOT NULL,
                    FilterJson NVARCHAR(MAX) NOT NULL,
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_SavedFilters_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT FK_SavedFilters_Users FOREIGN KEY (UserId) REFERENCES dbo.Users(Id) ON DELETE CASCADE,
                    CONSTRAINT FK_SavedFilters_Projects FOREIGN KEY (ProjectId) REFERENCES dbo.Projects(Id) ON DELETE SET NULL
                );
            END;

            IF OBJECT_ID(N'dbo.ProjectIntegrations', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.ProjectIntegrations
                (
                    Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                    ProjectId INT NOT NULL,
                    Provider NVARCHAR(32) NOT NULL,
                    RepoFullName NVARCHAR(260) NOT NULL,
                    AccessToken NVARCHAR(512) NULL,
                    WebhookSecret NVARCHAR(128) NOT NULL,
                    IsConnected BIT NOT NULL CONSTRAINT DF_ProjectIntegrations_IsConnected DEFAULT (1),
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_ProjectIntegrations_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    UpdatedUtc DATETIME2(3) NULL,
                    CONSTRAINT FK_ProjectIntegrations_Projects FOREIGN KEY (ProjectId) REFERENCES dbo.Projects(Id) ON DELETE CASCADE,
                    CONSTRAINT UX_ProjectIntegrations UNIQUE (ProjectId, Provider)
                );
            END;

            IF OBJECT_ID(N'dbo.IssueExternalLinks', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.IssueExternalLinks
                (
                    Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                    IssueId INT NOT NULL,
                    Provider NVARCHAR(32) NOT NULL,
                    ExternalType NVARCHAR(32) NOT NULL,
                    ExternalUrl NVARCHAR(600) NOT NULL,
                    Title NVARCHAR(200) NOT NULL,
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_IssueExternalLinks_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT FK_IssueExternalLinks_Issues FOREIGN KEY (IssueId) REFERENCES dbo.Issues(Id) ON DELETE CASCADE
                );
            END;

            IF OBJECT_ID(N'dbo.IssueBuildStatuses', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.IssueBuildStatuses
                (
                    Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                    IssueId INT NOT NULL,
                    Pipeline NVARCHAR(120) NOT NULL,
                    Status NVARCHAR(32) NOT NULL,
                    Url NVARCHAR(600) NOT NULL,
                    UpdatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_IssueBuildStatuses_UpdatedUtc DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT FK_IssueBuildStatuses_Issues FOREIGN KEY (IssueId) REFERENCES dbo.Issues(Id) ON DELETE CASCADE,
                    CONSTRAINT UX_IssueBuildStatuses UNIQUE (IssueId, Pipeline)
                );
            END;

            IF OBJECT_ID(N'dbo.WebhookSubscriptions', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.WebhookSubscriptions
                (
                    Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                    ProjectId INT NULL,
                    EventType NVARCHAR(64) NOT NULL,
                    TargetUrl NVARCHAR(600) NOT NULL,
                    Secret NVARCHAR(128) NOT NULL,
                    IsActive BIT NOT NULL CONSTRAINT DF_WebhookSubscriptions_IsActive DEFAULT (1),
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_WebhookSubscriptions_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT FK_WebhookSubscriptions_Projects FOREIGN KEY (ProjectId) REFERENCES dbo.Projects(Id) ON DELETE CASCADE
                );
            END;

            IF OBJECT_ID(N'dbo.ApiKeys', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.ApiKeys
                (
                    Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                    UserId INT NOT NULL,
                    Name NVARCHAR(120) NOT NULL,
                    KeyPrefix NVARCHAR(16) NOT NULL,
                    KeyHash NVARCHAR(255) NOT NULL,
                    IsRevoked BIT NOT NULL CONSTRAINT DF_ApiKeys_IsRevoked DEFAULT (0),
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_ApiKeys_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT FK_ApiKeys_Users FOREIGN KEY (UserId) REFERENCES dbo.Users(Id) ON DELETE CASCADE
                );
                CREATE INDEX IX_ApiKeys_KeyPrefix ON dbo.ApiKeys(KeyPrefix) WHERE IsRevoked = 0;
            END;

            IF OBJECT_ID(N'dbo.IssueEditLocks', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.IssueEditLocks
                (
                    IssueId INT NOT NULL,
                    FieldName NVARCHAR(64) NOT NULL,
                    UserId INT NOT NULL,
                    ExpiresUtc DATETIME2(3) NOT NULL,
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_IssueEditLocks_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT PK_IssueEditLocks PRIMARY KEY (IssueId, FieldName),
                    CONSTRAINT FK_IssueEditLocks_Issues FOREIGN KEY (IssueId) REFERENCES dbo.Issues(Id) ON DELETE CASCADE,
                    CONSTRAINT FK_IssueEditLocks_Users FOREIGN KEY (UserId) REFERENCES dbo.Users(Id)
                );
            END;

            IF OBJECT_ID(N'dbo.AutomationRules', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.AutomationRules
                (
                    Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                    ProjectId INT NOT NULL,
                    Name NVARCHAR(120) NOT NULL,
                    TriggerType NVARCHAR(64) NOT NULL,
                    ConditionsJson NVARCHAR(MAX) NOT NULL CONSTRAINT DF_AutomationRules_ConditionsJson DEFAULT (N'{}'),
                    ActionsJson NVARCHAR(MAX) NOT NULL CONSTRAINT DF_AutomationRules_ActionsJson DEFAULT (N'[]'),
                    IsActive BIT NOT NULL CONSTRAINT DF_AutomationRules_IsActive DEFAULT (1),
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_AutomationRules_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT FK_AutomationRules_Projects FOREIGN KEY (ProjectId) REFERENCES dbo.Projects(Id) ON DELETE CASCADE
                );
            END;

            IF OBJECT_ID(N'dbo.PasswordResetTokens', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.PasswordResetTokens
                (
                    Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                    UserId INT NOT NULL,
                    TokenHash NVARCHAR(128) NOT NULL,
                    ExpiresUtc DATETIME2(3) NOT NULL,
                    UsedUtc DATETIME2(3) NULL,
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_PasswordResetTokens_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT FK_PasswordResetTokens_Users FOREIGN KEY (UserId) REFERENCES dbo.Users(Id) ON DELETE CASCADE
                );
                CREATE INDEX IX_PasswordResetTokens_Hash ON dbo.PasswordResetTokens(TokenHash);
            END;

            IF COL_LENGTH('dbo.Notifications', 'IssueKey') IS NULL
                ALTER TABLE dbo.Notifications ADD IssueKey NVARCHAR(24) NULL;
            IF COL_LENGTH('dbo.Notifications', 'ProjectKey') IS NULL
                ALTER TABLE dbo.Notifications ADD ProjectKey NVARCHAR(16) NULL;
            """;

        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<int> InsertNotificationAsync(
        int userId, string type, string title, string body, string url, string? issueKey, string? projectKey)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string sql = """
            INSERT INTO Notifications
            (UserId, [Type], Title, Body, Url, IssueKey, ProjectKey, IsRead, CreatedUtc, CreatedBy)
            OUTPUT INSERTED.Id
            VALUES
            (@UserId, @Type, @Title, @Body, @Url, @IssueKey, @ProjectKey, 0, SYSUTCDATETIME(), @CreatedBy);
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@Type", type);
        command.Parameters.AddWithValue("@Title", title);
        command.Parameters.AddWithValue("@Body", body);
        command.Parameters.AddWithValue("@Url", url);
        command.Parameters.Add("@IssueKey", SqlDbType.NVarChar, 24).Value = issueKey ?? (object)DBNull.Value;
        command.Parameters.Add("@ProjectKey", SqlDbType.NVarChar, 16).Value = projectKey ?? (object)DBNull.Value;
        command.Parameters.AddWithValue("@CreatedBy", (object?)GetActorUserId() ?? DBNull.Value);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    public async Task<bool> GetUserEmailNotificationsEnabledAsync(int userId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        const string sql = "SELECT EmailNotificationsEnabled FROM Users WHERE Id = @UserId;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@UserId", userId);
        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull || Convert.ToBoolean(result);
    }

    public async Task<IReadOnlyList<AuditEventSummary>> GetIssueActivityAsync(int issueId, int take = 50)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT TOP (@Take)
                ae.Id,
                ae.ActionType,
                CONCAT(u.FirstName, N' ', u.LastName) AS ActorName,
                ae.[Description],
                ae.FieldName,
                ae.OldValue,
                ae.NewValue,
                ae.CreatedUtc
            FROM AuditEvents ae
            LEFT JOIN Users u ON u.Id = ae.ActorUserId
            WHERE ae.EntityType = N'Issue' AND ae.EntityId = @IssueId
            ORDER BY ae.CreatedUtc DESC, ae.Id DESC;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@IssueId", issueId);
        command.Parameters.AddWithValue("@Take", take <= 0 ? 50 : Math.Min(take, 200));

        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<AuditEventSummary>();
        while (await reader.ReadAsync())
        {
            result.Add(new AuditEventSummary
            {
                Id = reader.GetInt64(0),
                ActionType = reader.GetString(1),
                ActorName = reader.IsDBNull(2) ? null : reader.GetString(2),
                Description = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                FieldName = reader.IsDBNull(4) ? null : reader.GetString(4),
                OldValue = reader.IsDBNull(5) ? null : reader.GetString(5),
                NewValue = reader.IsDBNull(6) ? null : reader.GetString(6),
                CreatedUtc = reader.GetDateTime(7)
            });
        }

        return result;
    }

    public async Task<IReadOnlyList<SprintSummary>> GetProjectSprintsAsync(int projectId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT
                s.Id, s.ProjectId, s.Name, s.Goal, s.StartDate, s.EndDate, s.Status,
                (SELECT COUNT(*) FROM Issues i WHERE i.SprintId = s.Id AND ISNULL(i.IsArchived, 0) = 0),
                ISNULL((SELECT SUM(i.StoryPoints) FROM Issues i WHERE i.SprintId = s.Id AND ISNULL(i.IsArchived, 0) = 0), 0)
            FROM Sprints s
            WHERE s.ProjectId = @ProjectId
            ORDER BY s.StartDate DESC, s.Id DESC;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<SprintSummary>();
        while (await reader.ReadAsync())
        {
            result.Add(new SprintSummary
            {
                Id = reader.GetInt32(0),
                ProjectId = reader.GetInt32(1),
                Name = reader.GetString(2),
                Goal = reader.GetString(3),
                StartDate = reader.GetDateTime(4),
                EndDate = reader.GetDateTime(5),
                Status = reader.GetString(6),
                IssueCount = reader.GetInt32(7),
                TotalStoryPoints = reader.GetInt32(8)
            });
        }

        return result;
    }

    public async Task<int> CreateSprintAsync(SprintCreateInput input)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string sql = """
            INSERT INTO Sprints (ProjectId, Name, Goal, StartDate, EndDate, Status, CreatedUtc)
            OUTPUT INSERTED.Id
            VALUES (@ProjectId, @Name, @Goal, @StartDate, @EndDate, N'Planned', SYSUTCDATETIME());
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ProjectId", input.ProjectId);
        command.Parameters.AddWithValue("@Name", input.Name);
        command.Parameters.AddWithValue("@Goal", input.Goal);
        command.Parameters.AddWithValue("@StartDate", input.StartDate.Date);
        command.Parameters.AddWithValue("@EndDate", input.EndDate.Date);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    public async Task ActivateSprintAsync(int sprintId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string sql = """
            DECLARE @ProjectId INT = (SELECT ProjectId FROM Sprints WHERE Id = @SprintId);
            IF @ProjectId IS NULL RETURN;

            UPDATE Sprints
            SET Status = N'Planned', UpdatedUtc = SYSUTCDATETIME()
            WHERE ProjectId = @ProjectId AND Status = N'Active' AND Id <> @SprintId;

            UPDATE Sprints
            SET Status = N'Active', UpdatedUtc = SYSUTCDATETIME()
            WHERE Id = @SprintId;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@SprintId", sprintId);
        await command.ExecuteNonQueryAsync();
    }

    public async Task CloseSprintAsync(int sprintId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string sql = """
            UPDATE Sprints
            SET Status = N'Closed', UpdatedUtc = SYSUTCDATETIME()
            WHERE Id = @SprintId;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@SprintId", sprintId);
        await command.ExecuteNonQueryAsync();
    }

    public async Task AssignIssueToSprintAsync(int issueId, int? sprintId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string sql = """
            UPDATE Issues
            SET SprintId = @SprintId, UpdatedUtc = SYSUTCDATETIME(), UpdatedBy = @UpdatedBy
            WHERE Id = @IssueId;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@SprintId", SqlDbType.Int).Value = sprintId ?? (object)DBNull.Value;
        command.Parameters.AddWithValue("@IssueId", issueId);
        command.Parameters.AddWithValue("@UpdatedBy", (object?)GetActorUserId() ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<IReadOnlyList<IssueSummary>> GetSprintIssuesAsync(int sprintId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        return await GetIssueSummariesAsync(connection, null, null, null, actorUserId: GetActorUserId(), sprintId: sprintId);
    }

    public async Task<IReadOnlyList<IssueSummary>> GetBacklogIssuesAsync(int projectId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        return await GetIssueSummariesAsync(connection, null, null, projectId, actorUserId: GetActorUserId(), onlyUnassignedSprint: true);
    }

    public async Task<IReadOnlyList<BurndownPoint>> GetSprintBurndownAsync(int sprintId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sprintSql = "SELECT StartDate, EndDate FROM Sprints WHERE Id = @SprintId;";
        await using var sprintCmd = new SqlCommand(sprintSql, connection);
        sprintCmd.Parameters.AddWithValue("@SprintId", sprintId);
        await using var sprintReader = await sprintCmd.ExecuteReaderAsync();
        if (!await sprintReader.ReadAsync())
        {
            return [];
        }

        var start = sprintReader.GetDateTime(0).Date;
        var end = sprintReader.GetDateTime(1).Date;
        await sprintReader.CloseAsync();

        var today = DateTime.UtcNow.Date;
        var lastDay = end < today ? end : today;
        if (lastDay < start)
        {
            lastDay = start;
        }

        var points = new List<BurndownPoint>();
        for (var day = start; day <= lastDay; day = day.AddDays(1))
        {
            const string sql = """
                SELECT
                    ISNULL(SUM(CASE WHEN i.Status <> N'Done' OR CAST(i.UpdatedUtc AS DATE) > @Day THEN ISNULL(i.StoryPoints, 0) ELSE 0 END), 0),
                    COUNT(CASE WHEN i.Status <> N'Done' OR CAST(i.UpdatedUtc AS DATE) > @Day THEN 1 END)
                FROM Issues i
                WHERE i.SprintId = @SprintId AND ISNULL(i.IsArchived, 0) = 0;
                """;

            await using var command = new SqlCommand(sql, connection);
            command.Parameters.AddWithValue("@SprintId", sprintId);
            command.Parameters.AddWithValue("@Day", day);
            await using var reader = await command.ExecuteReaderAsync();
            await reader.ReadAsync();
            points.Add(new BurndownPoint
            {
                Date = day,
                RemainingPoints = reader.GetInt32(0),
                RemainingIssues = reader.GetInt32(1)
            });
        }

        return points;
    }

    public async Task<IReadOnlyList<VelocityPoint>> GetProjectVelocityAsync(int projectId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT s.Name, ISNULL(SUM(i.StoryPoints), 0)
            FROM Sprints s
            LEFT JOIN Issues i ON i.SprintId = s.Id AND i.Status = N'Done' AND ISNULL(i.IsArchived, 0) = 0
            WHERE s.ProjectId = @ProjectId AND s.Status = N'Closed'
            GROUP BY s.Id, s.Name, s.EndDate
            ORDER BY s.EndDate, s.Id;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<VelocityPoint>();
        while (await reader.ReadAsync())
        {
            result.Add(new VelocityPoint
            {
                SprintName = reader.GetString(0),
                CompletedPoints = reader.GetInt32(1)
            });
        }

        return result;
    }

    public async Task<IReadOnlyList<IssueLinkRef>> GetIssueLinksAsync(int issueId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT l.Id, l.SourceIssueId, l.TargetIssueId, l.LinkType, ti.IssueKey, ti.Title
            FROM IssueLinks l
            INNER JOIN Issues ti ON ti.Id = l.TargetIssueId
            WHERE l.SourceIssueId = @IssueId
            UNION ALL
            SELECT l.Id, l.SourceIssueId, l.TargetIssueId, l.LinkType, si.IssueKey, si.Title
            FROM IssueLinks l
            INNER JOIN Issues si ON si.Id = l.SourceIssueId
            WHERE l.TargetIssueId = @IssueId
            ORDER BY Id;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@IssueId", issueId);
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<IssueLinkRef>();
        while (await reader.ReadAsync())
        {
            result.Add(new IssueLinkRef
            {
                Id = reader.GetInt32(0),
                SourceIssueId = reader.GetInt32(1),
                TargetIssueId = reader.GetInt32(2),
                LinkType = reader.GetString(3),
                TargetIssueKey = reader.GetString(4),
                TargetTitle = reader.GetString(5)
            });
        }

        return result;
    }

    public async Task AddIssueLinkAsync(int sourceIssueId, int targetIssueId, string linkType)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string sql = """
            IF NOT EXISTS (
                SELECT 1 FROM IssueLinks
                WHERE SourceIssueId = @SourceIssueId AND TargetIssueId = @TargetIssueId AND LinkType = @LinkType)
            INSERT INTO IssueLinks (SourceIssueId, TargetIssueId, LinkType, CreatedUtc)
            VALUES (@SourceIssueId, @TargetIssueId, @LinkType, SYSUTCDATETIME());
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@SourceIssueId", sourceIssueId);
        command.Parameters.AddWithValue("@TargetIssueId", targetIssueId);
        command.Parameters.AddWithValue("@LinkType", linkType);
        await command.ExecuteNonQueryAsync();
    }

    public async Task RemoveIssueLinkAsync(int linkId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string sql = "DELETE FROM IssueLinks WHERE Id = @LinkId;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@LinkId", linkId);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<IReadOnlyList<LabelItem>> GetProjectLabelsAsync(int projectId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT Id, ProjectId, Name, Color FROM Labels WHERE ProjectId = @ProjectId ORDER BY Name;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<LabelItem>();
        while (await reader.ReadAsync())
        {
            result.Add(new LabelItem
            {
                Id = reader.GetInt32(0),
                ProjectId = reader.GetInt32(1),
                Name = reader.GetString(2),
                Color = reader.GetString(3)
            });
        }

        return result;
    }

    public async Task<int> CreateLabelAsync(int projectId, string name, string color)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            INSERT INTO Labels (ProjectId, Name, Color)
            OUTPUT INSERTED.Id
            VALUES (@ProjectId, @Name, @Color);
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        command.Parameters.AddWithValue("@Name", name);
        command.Parameters.AddWithValue("@Color", color);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    public async Task SetIssueLabelsAsync(int issueId, IReadOnlyList<int> labelIds)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();

        try
        {
            await using (var deleteCmd = new SqlCommand("DELETE FROM IssueLabels WHERE IssueId = @IssueId;", connection, transaction))
            {
                deleteCmd.Parameters.AddWithValue("@IssueId", issueId);
                await deleteCmd.ExecuteNonQueryAsync();
            }

            foreach (var labelId in labelIds.Distinct())
            {
                const string insertSql = """
                    IF NOT EXISTS (SELECT 1 FROM IssueLabels WHERE IssueId = @IssueId AND LabelId = @LabelId)
                    INSERT INTO IssueLabels (IssueId, LabelId) VALUES (@IssueId, @LabelId);
                    """;
                await using var insertCmd = new SqlCommand(insertSql, connection, transaction);
                insertCmd.Parameters.AddWithValue("@IssueId", issueId);
                insertCmd.Parameters.AddWithValue("@LabelId", labelId);
                await insertCmd.ExecuteNonQueryAsync();
            }

            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task<IReadOnlyList<LabelItem>> GetIssueLabelsAsync(int issueId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT l.Id, l.ProjectId, l.Name, l.Color
            FROM IssueLabels il
            INNER JOIN Labels l ON l.Id = il.LabelId
            WHERE il.IssueId = @IssueId
            ORDER BY l.Name;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@IssueId", issueId);
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<LabelItem>();
        while (await reader.ReadAsync())
        {
            result.Add(new LabelItem
            {
                Id = reader.GetInt32(0),
                ProjectId = reader.GetInt32(1),
                Name = reader.GetString(2),
                Color = reader.GetString(3)
            });
        }

        return result;
    }

    public async Task<IReadOnlyList<ComponentItem>> GetProjectComponentsAsync(int projectId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT Id, ProjectId, Name, Description FROM Components WHERE ProjectId = @ProjectId ORDER BY Name;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<ComponentItem>();
        while (await reader.ReadAsync())
        {
            result.Add(new ComponentItem
            {
                Id = reader.GetInt32(0),
                ProjectId = reader.GetInt32(1),
                Name = reader.GetString(2),
                Description = reader.GetString(3)
            });
        }

        return result;
    }

    public async Task<int> CreateComponentAsync(int projectId, string name, string description)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            INSERT INTO Components (ProjectId, Name, Description)
            OUTPUT INSERTED.Id
            VALUES (@ProjectId, @Name, @Description);
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        command.Parameters.AddWithValue("@Name", name);
        command.Parameters.AddWithValue("@Description", description);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    public async Task SetIssueComponentsAsync(int issueId, IReadOnlyList<int> componentIds)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();

        try
        {
            await using (var deleteCmd = new SqlCommand("DELETE FROM IssueComponents WHERE IssueId = @IssueId;", connection, transaction))
            {
                deleteCmd.Parameters.AddWithValue("@IssueId", issueId);
                await deleteCmd.ExecuteNonQueryAsync();
            }

            foreach (var componentId in componentIds.Distinct())
            {
                const string insertSql = """
                    INSERT INTO IssueComponents (IssueId, ComponentId) VALUES (@IssueId, @ComponentId);
                    """;
                await using var insertCmd = new SqlCommand(insertSql, connection, transaction);
                insertCmd.Parameters.AddWithValue("@IssueId", issueId);
                insertCmd.Parameters.AddWithValue("@ComponentId", componentId);
                await insertCmd.ExecuteNonQueryAsync();
            }

            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task<IReadOnlyList<VersionItem>> GetProjectVersionsAsync(int projectId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT Id, ProjectId, Name, ReleaseDate, IsReleased
            FROM Versions WHERE ProjectId = @ProjectId ORDER BY ReleaseDate DESC, Name;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<VersionItem>();
        while (await reader.ReadAsync())
        {
            result.Add(new VersionItem
            {
                Id = reader.GetInt32(0),
                ProjectId = reader.GetInt32(1),
                Name = reader.GetString(2),
                ReleaseDate = reader.IsDBNull(3) ? null : reader.GetDateTime(3),
                IsReleased = reader.GetBoolean(4)
            });
        }

        return result;
    }

    public async Task<int> CreateVersionAsync(int projectId, string name, DateTime? releaseDate)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            INSERT INTO Versions (ProjectId, Name, ReleaseDate, IsReleased)
            OUTPUT INSERTED.Id
            VALUES (@ProjectId, @Name, @ReleaseDate, 0);
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        command.Parameters.AddWithValue("@Name", name);
        command.Parameters.Add("@ReleaseDate", SqlDbType.Date).Value = releaseDate?.Date ?? (object)DBNull.Value;
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    public async Task SetIssueFixVersionsAsync(int issueId, IReadOnlyList<int> versionIds)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();

        try
        {
            await using (var deleteCmd = new SqlCommand("DELETE FROM IssueFixVersions WHERE IssueId = @IssueId;", connection, transaction))
            {
                deleteCmd.Parameters.AddWithValue("@IssueId", issueId);
                await deleteCmd.ExecuteNonQueryAsync();
            }

            foreach (var versionId in versionIds.Distinct())
            {
                const string insertSql = """
                    INSERT INTO IssueFixVersions (IssueId, VersionId) VALUES (@IssueId, @VersionId);
                    """;
                await using var insertCmd = new SqlCommand(insertSql, connection, transaction);
                insertCmd.Parameters.AddWithValue("@IssueId", issueId);
                insertCmd.Parameters.AddWithValue("@VersionId", versionId);
                await insertCmd.ExecuteNonQueryAsync();
            }

            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task AddIssueWatcherAsync(int issueId, int userId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            IF NOT EXISTS (SELECT 1 FROM IssueWatchers WHERE IssueId = @IssueId AND UserId = @UserId)
            INSERT INTO IssueWatchers (IssueId, UserId, CreatedUtc) VALUES (@IssueId, @UserId, SYSUTCDATETIME());
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@IssueId", issueId);
        command.Parameters.AddWithValue("@UserId", userId);
        await command.ExecuteNonQueryAsync();
    }

    public async Task RemoveIssueWatcherAsync(int issueId, int userId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = "DELETE FROM IssueWatchers WHERE IssueId = @IssueId AND UserId = @UserId;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@IssueId", issueId);
        command.Parameters.AddWithValue("@UserId", userId);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<IReadOnlyList<string>> GetIssueWatcherNamesAsync(int issueId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT CONCAT(u.FirstName, N' ', u.LastName)
            FROM IssueWatchers w
            INNER JOIN Users u ON u.Id = w.UserId
            WHERE w.IssueId = @IssueId
            ORDER BY u.FirstName, u.LastName;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@IssueId", issueId);
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<string>();
        while (await reader.ReadAsync())
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }

    public async Task NotifyWatchersAsync(int issueId, string title, string body, string url, int excludeUserId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string metaSql = """
            SELECT i.IssueKey, p.[Key]
            FROM Issues i
            INNER JOIN Projects p ON p.Id = i.ProjectId
            WHERE i.Id = @IssueId;
            """;
        await using var metaCmd = new SqlCommand(metaSql, connection);
        metaCmd.Parameters.AddWithValue("@IssueId", issueId);
        await using var metaReader = await metaCmd.ExecuteReaderAsync();
        if (!await metaReader.ReadAsync())
        {
            return;
        }

        var issueKey = metaReader.GetString(0);
        var projectKey = metaReader.GetString(1);
        await metaReader.CloseAsync();

        const string sql = """
            SELECT UserId FROM IssueWatchers
            WHERE IssueId = @IssueId AND UserId <> @ExcludeUserId;
            """;
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@IssueId", issueId);
        command.Parameters.AddWithValue("@ExcludeUserId", excludeUserId);
        await using var reader = await command.ExecuteReaderAsync();
        var watcherIds = new List<int>();
        while (await reader.ReadAsync())
        {
            watcherIds.Add(reader.GetInt32(0));
        }

        foreach (var watcherId in watcherIds)
        {
            var notificationId = await InsertNotificationAsync(
                watcherId, "Watcher", title, body, url, issueKey, projectKey);
            await DispatchNotificationAsync(new NotificationPayload(
                watcherId, "Watcher", title, body, url, issueKey, projectKey, notificationId));
        }
    }

    public async Task<IReadOnlyList<GlobalSearchResult>> SearchIssuesAsync(
        int actorUserId, string? query, int? projectId, string? status, string? issueType, int take = 50)
    {
        var page = await SearchIssuesPageAsync(actorUserId, query, projectId, status, issueType, 1, take <= 0 ? 50 : Math.Min(take, 200), "updated", "desc");
        return page.Items;
    }

    public async Task<PagedGlobalSearchResult> SearchIssuesPageAsync(
        int actorUserId,
        string? query,
        int? projectId,
        string? status,
        string? issueType,
        int pageNumber,
        int pageSize,
        string sort,
        string sortDir)
    {
        pageNumber = Math.Max(1, pageNumber);
        pageSize = Math.Clamp(pageSize, 5, 100);
        var offset = (pageNumber - 1) * pageSize;
        var orderBy = ResolveSearchSortColumn(sort);
        var direction = string.Equals(sortDir, "asc", StringComparison.OrdinalIgnoreCase) ? "ASC" : "DESC";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        var sql = $"""
            SELECT COUNT(*) OVER() AS TotalCount,
                i.Id, i.IssueKey, i.Title, p.[Key], i.Status, i.IssueType,
                ISNULL(CONCAT(ua.FirstName, N' ', ua.LastName), N'Unassigned') AS AssigneeName
            FROM Issues i
            INNER JOIN Projects p ON p.Id = i.ProjectId
            LEFT JOIN Users ua ON ua.Id = i.AssigneeUserId
            WHERE ISNULL(i.IsArchived, 0) = 0
              AND EXISTS (
                    SELECT 1 FROM UserProjectRights upr
                    WHERE upr.ProjectId = i.ProjectId AND upr.UserId = @ActorUserId)
              AND (@ProjectId IS NULL OR i.ProjectId = @ProjectId)
              AND (@Status IS NULL OR @Status = N'' OR i.Status = @Status)
              AND (@IssueType IS NULL OR @IssueType = N'' OR i.IssueType = @IssueType)
              AND (
                    @Query IS NULL OR @Query = N''
                    OR i.Title LIKE N'%' + @Query + N'%'
                    OR i.Summary LIKE N'%' + @Query + N'%'
                    OR i.IssueKey LIKE N'%' + @Query + N'%'
                  )
            ORDER BY {orderBy} {direction}, i.Id DESC
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ActorUserId", actorUserId);
        command.Parameters.Add("@ProjectId", SqlDbType.Int).Value = projectId ?? (object)DBNull.Value;
        command.Parameters.Add("@Status", SqlDbType.NVarChar, 40).Value = string.IsNullOrWhiteSpace(status) ? DBNull.Value : status;
        command.Parameters.Add("@IssueType", SqlDbType.NVarChar, 24).Value = string.IsNullOrWhiteSpace(issueType) ? DBNull.Value : issueType;
        command.Parameters.Add("@Query", SqlDbType.NVarChar, 140).Value = string.IsNullOrWhiteSpace(query) ? DBNull.Value : query;
        command.Parameters.AddWithValue("@Offset", offset);
        command.Parameters.AddWithValue("@PageSize", pageSize);

        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<GlobalSearchResult>();
        var totalCount = 0;
        while (await reader.ReadAsync())
        {
            if (totalCount == 0)
            {
                totalCount = reader.GetInt32(0);
            }

            result.Add(new GlobalSearchResult
            {
                Id = reader.GetInt32(1),
                IssueKey = reader.GetString(2),
                Title = reader.GetString(3),
                ProjectKey = reader.GetString(4),
                Status = reader.GetString(5),
                IssueType = reader.GetString(6),
                Assignee = reader.GetString(7)
            });
        }

        return new PagedGlobalSearchResult
        {
            TotalCount = totalCount,
            Items = result
        };
    }

    private static string ResolveSearchSortColumn(string sort) => sort.ToLowerInvariant() switch
    {
        "key" => "i.IssueKey",
        "title" => "i.Title",
        "project" => "p.[Key]",
        "type" => "i.IssueType",
        "status" => "i.Status",
        "assignee" => "AssigneeName",
        _ => "i.UpdatedUtc"
    };

    public async Task<int> SaveFilterAsync(int userId, string name, int? projectId, string filterJson)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            INSERT INTO SavedFilters (UserId, ProjectId, Name, FilterJson, CreatedUtc)
            OUTPUT INSERTED.Id
            VALUES (@UserId, @ProjectId, @Name, @FilterJson, SYSUTCDATETIME());
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.Add("@ProjectId", SqlDbType.Int).Value = projectId ?? (object)DBNull.Value;
        command.Parameters.AddWithValue("@Name", name);
        command.Parameters.AddWithValue("@FilterJson", filterJson);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    public async Task<IReadOnlyList<SavedFilter>> GetSavedFiltersAsync(int userId, int? projectId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT Id, UserId, ProjectId, Name, FilterJson
            FROM SavedFilters
            WHERE UserId = @UserId
              AND (@ProjectId IS NULL OR ProjectId = @ProjectId OR ProjectId IS NULL)
            ORDER BY Name;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.Add("@ProjectId", SqlDbType.Int).Value = projectId ?? (object)DBNull.Value;
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<SavedFilter>();
        while (await reader.ReadAsync())
        {
            result.Add(new SavedFilter
            {
                Id = reader.GetInt32(0),
                UserId = reader.GetInt32(1),
                ProjectId = reader.IsDBNull(2) ? null : reader.GetInt32(2),
                Name = reader.GetString(3),
                FilterJson = reader.GetString(4)
            });
        }

        return result;
    }

    public async Task BulkUpdateIssuesAsync(int actorUserId, BulkUpdateInput input)
    {
        if (input.IssueIds.Count == 0)
        {
            return;
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();

        try
        {
            var idList = input.IssueIds.Distinct().ToList();
            var inClause = string.Join(",", idList.Select((_, i) => $"@IssueId{i}"));

            var accessSql = $"""
                SELECT TOP 1 i.Id
                FROM Issues i
                WHERE i.Id IN ({inClause})
                  AND NOT EXISTS (
                        SELECT 1 FROM UserProjectRights upr
                        WHERE upr.ProjectId = i.ProjectId AND upr.UserId = @ActorUserId);
                """;
            await using (var accessCmd = new SqlCommand(accessSql, connection, transaction))
            {
                accessCmd.Parameters.AddWithValue("@ActorUserId", actorUserId);
                for (var i = 0; i < idList.Count; i++)
                {
                    accessCmd.Parameters.AddWithValue($"@IssueId{i}", idList[i]);
                }

                var denied = await accessCmd.ExecuteScalarAsync();
                if (denied is not null and not DBNull)
                {
                    throw new UnauthorizedAccessException("You do not have access to one or more selected work items.");
                }
            }

            int? assigneeUserId = null;
            if (!string.IsNullOrWhiteSpace(input.Assignee))
            {
                var projectId = await GetIssueProjectIdAsync(connection, transaction, idList[0])
                    ?? throw new InvalidOperationException("Work item was not found.");
                assigneeUserId = await ResolveProjectAssigneeUserIdAsync(connection, transaction, projectId, input.Assignee.Trim());
            }

            foreach (var issueId in idList)
            {
                string? oldStatus = null;
                int? oldAssigneeUserId = null;
                string? issueKey = null;
                string? projectKey = null;
                int? assigneeForNotify = null;

                const string readSql = """
                    SELECT i.Status, i.AssigneeUserId, i.IssueKey, p.[Key]
                    FROM Issues i
                    INNER JOIN Projects p ON p.Id = i.ProjectId
                    WHERE i.Id = @IssueId;
                    """;
                await using (var readCmd = new SqlCommand(readSql, connection, transaction))
                {
                    readCmd.Parameters.AddWithValue("@IssueId", issueId);
                    await using var reader = await readCmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        oldStatus = reader.GetString(0);
                        oldAssigneeUserId = reader.GetInt32(1);
                        issueKey = reader.GetString(2);
                        projectKey = reader.GetString(3);
                    }
                }

                var sets = new List<string>();
                await using var updateCmd = new SqlCommand { Connection = connection, Transaction = transaction };

                if (!string.IsNullOrWhiteSpace(input.Status))
                {
                    sets.Add("Status = @Status");
                    updateCmd.Parameters.AddWithValue("@Status", input.Status);
                }

                if (assigneeUserId.HasValue)
                {
                    sets.Add("AssigneeUserId = @AssigneeUserId");
                    updateCmd.Parameters.AddWithValue("@AssigneeUserId", assigneeUserId.Value);
                    assigneeForNotify = assigneeUserId.Value;
                }

                if (input.SprintId.HasValue)
                {
                    sets.Add("SprintId = @SprintId");
                    updateCmd.Parameters.Add("@SprintId", SqlDbType.Int).Value = input.SprintId.Value;
                }

                if (sets.Count > 0)
                {
                    sets.Add("UpdatedUtc = SYSUTCDATETIME()");
                    sets.Add("UpdatedBy = @UpdatedBy");
                    updateCmd.Parameters.AddWithValue("@UpdatedBy", actorUserId);
                    updateCmd.Parameters.AddWithValue("@IssueId", issueId);
                    updateCmd.CommandText = $"UPDATE Issues SET {string.Join(", ", sets)} WHERE Id = @IssueId;";
                    await updateCmd.ExecuteNonQueryAsync();
                }

                if (input.LabelId.HasValue)
                {
                    const string labelSql = """
                        IF NOT EXISTS (SELECT 1 FROM IssueLabels WHERE IssueId = @IssueId AND LabelId = @LabelId)
                        INSERT INTO IssueLabels (IssueId, LabelId) VALUES (@IssueId, @LabelId);
                        """;
                    await using var labelCmd = new SqlCommand(labelSql, connection, transaction);
                    labelCmd.Parameters.AddWithValue("@IssueId", issueId);
                    labelCmd.Parameters.AddWithValue("@LabelId", input.LabelId.Value);
                    await labelCmd.ExecuteNonQueryAsync();
                }

                if (issueKey is null || projectKey is null)
                {
                    continue;
                }

                var url = $"/Issues/Details/{issueId}";

                if (!string.IsNullOrWhiteSpace(input.Status)
                    && !string.Equals(oldStatus, input.Status, StringComparison.Ordinal)
                    && oldAssigneeUserId.HasValue
                    && oldAssigneeUserId.Value != actorUserId)
                {
                    var title = $"{issueKey} status changed";
                    var body = $"Status updated to {IssueStatusExtensions.ToLabel(input.Status!)}.";
                    var notificationId = await InsertNotificationAsync(
                        oldAssigneeUserId.Value, "StatusChange", title, body, url, issueKey, projectKey);
                    await DispatchNotificationAsync(new NotificationPayload(
                        oldAssigneeUserId.Value, "StatusChange", title, body, url, issueKey, projectKey, notificationId));
                }

                if (assigneeForNotify.HasValue
                    && assigneeForNotify.Value != oldAssigneeUserId
                    && assigneeForNotify.Value != actorUserId)
                {
                    var title = $"Assigned to {issueKey}";
                    var body = $"You were assigned to {issueKey}.";
                    var notificationId = await InsertNotificationAsync(
                        assigneeForNotify.Value, "Assignment", title, body, url, issueKey, projectKey);
                    await DispatchNotificationAsync(new NotificationPayload(
                        assigneeForNotify.Value, "Assignment", title, body, url, issueKey, projectKey, notificationId));
                }
            }

            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task ArchiveIssueAsync(int issueId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string sql = """
            UPDATE Issues
            SET IsArchived = 1, ArchivedUtc = SYSUTCDATETIME(), UpdatedUtc = SYSUTCDATETIME(), UpdatedBy = @UpdatedBy
            WHERE Id = @IssueId;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@IssueId", issueId);
        command.Parameters.AddWithValue("@UpdatedBy", (object?)GetActorUserId() ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
    }

    public async Task UpdateCommentAsync(int commentId, string body, int actorUserId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string sql = """
            UPDATE Comments
            SET Body = @Body, UpdatedUtc = SYSUTCDATETIME(), UpdatedBy = @UpdatedBy
            WHERE Id = @CommentId AND AuthorUserId = @ActorUserId AND ISNULL(IsDeleted, 0) = 0;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Body", body);
        command.Parameters.AddWithValue("@CommentId", commentId);
        command.Parameters.AddWithValue("@ActorUserId", actorUserId);
        command.Parameters.AddWithValue("@UpdatedBy", actorUserId);
        var rows = await command.ExecuteNonQueryAsync();
        if (rows == 0)
        {
            throw new InvalidOperationException("Comment was not found or you are not allowed to edit it.");
        }
    }

    public async Task DeleteCommentAsync(int commentId, int actorUserId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string sql = """
            UPDATE Comments
            SET IsDeleted = 1, UpdatedUtc = SYSUTCDATETIME(), UpdatedBy = @UpdatedBy
            WHERE Id = @CommentId AND AuthorUserId = @ActorUserId AND ISNULL(IsDeleted, 0) = 0;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@CommentId", commentId);
        command.Parameters.AddWithValue("@ActorUserId", actorUserId);
        command.Parameters.AddWithValue("@UpdatedBy", actorUserId);
        var rows = await command.ExecuteNonQueryAsync();
        if (rows == 0)
        {
            throw new InvalidOperationException("Comment was not found or you are not allowed to delete it.");
        }
    }

    public async Task<ProjectIntegration?> GetProjectIntegrationAsync(int projectId, string provider)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT Id, ProjectId, Provider, RepoFullName, WebhookSecret, IsConnected
            FROM ProjectIntegrations
            WHERE ProjectId = @ProjectId AND Provider = @Provider;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        command.Parameters.AddWithValue("@Provider", provider);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new ProjectIntegration
        {
            Id = reader.GetInt32(0),
            ProjectId = reader.GetInt32(1),
            Provider = reader.GetString(2),
            RepoFullName = reader.GetString(3),
            WebhookSecret = reader.GetString(4),
            IsConnected = reader.GetBoolean(5)
        };
    }

    public async Task SaveProjectIntegrationAsync(
        int projectId, string provider, string repoFullName, string? accessToken, string webhookSecret)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string sql = """
            MERGE ProjectIntegrations AS t
            USING (SELECT @ProjectId AS ProjectId, @Provider AS Provider) AS s
            ON t.ProjectId = s.ProjectId AND t.Provider = s.Provider
            WHEN MATCHED THEN
                UPDATE SET
                    RepoFullName = @RepoFullName,
                    AccessToken = COALESCE(@AccessToken, t.AccessToken),
                    WebhookSecret = @WebhookSecret,
                    IsConnected = 1,
                    UpdatedUtc = SYSUTCDATETIME()
            WHEN NOT MATCHED THEN
                INSERT (ProjectId, Provider, RepoFullName, AccessToken, WebhookSecret, IsConnected, CreatedUtc)
                VALUES (@ProjectId, @Provider, @RepoFullName, @AccessToken, @WebhookSecret, 1, SYSUTCDATETIME());
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        command.Parameters.AddWithValue("@Provider", provider);
        command.Parameters.AddWithValue("@RepoFullName", repoFullName);
        command.Parameters.Add("@AccessToken", SqlDbType.NVarChar, 512).Value = accessToken ?? (object)DBNull.Value;
        command.Parameters.AddWithValue("@WebhookSecret", webhookSecret);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<IReadOnlyList<IssueExternalLink>> GetIssueExternalLinksAsync(int issueId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT Id, IssueId, Provider, ExternalType, ExternalUrl, Title
            FROM IssueExternalLinks WHERE IssueId = @IssueId ORDER BY Id;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@IssueId", issueId);
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<IssueExternalLink>();
        while (await reader.ReadAsync())
        {
            result.Add(new IssueExternalLink
            {
                Id = reader.GetInt32(0),
                IssueId = reader.GetInt32(1),
                Provider = reader.GetString(2),
                ExternalType = reader.GetString(3),
                ExternalUrl = reader.GetString(4),
                Title = reader.GetString(5)
            });
        }

        return result;
    }

    public async Task AddIssueExternalLinkAsync(
        int issueId, string provider, string externalType, string url, string title)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            INSERT INTO IssueExternalLinks (IssueId, Provider, ExternalType, ExternalUrl, Title, CreatedUtc)
            VALUES (@IssueId, @Provider, @ExternalType, @ExternalUrl, @Title, SYSUTCDATETIME());
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@IssueId", issueId);
        command.Parameters.AddWithValue("@Provider", provider);
        command.Parameters.AddWithValue("@ExternalType", externalType);
        command.Parameters.AddWithValue("@ExternalUrl", url);
        command.Parameters.AddWithValue("@Title", title);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<int?> ResolveIssueIdByKeyAsync(string issueKey)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = "SELECT Id FROM Issues WHERE IssueKey = @IssueKey;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@IssueKey", issueKey);
        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? null : Convert.ToInt32(result);
    }

    public async Task<IReadOnlyList<IssueBuildStatus>> GetIssueBuildStatusesAsync(int issueId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT Id, IssueId, Pipeline, Status, Url, UpdatedUtc
            FROM IssueBuildStatuses WHERE IssueId = @IssueId ORDER BY Pipeline;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@IssueId", issueId);
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<IssueBuildStatus>();
        while (await reader.ReadAsync())
        {
            result.Add(new IssueBuildStatus
            {
                Id = reader.GetInt32(0),
                IssueId = reader.GetInt32(1),
                Pipeline = reader.GetString(2),
                Status = reader.GetString(3),
                Url = reader.GetString(4),
                UpdatedUtc = reader.GetDateTime(5)
            });
        }

        return result;
    }

    public async Task UpsertIssueBuildStatusAsync(int issueId, string pipeline, string status, string url)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            MERGE IssueBuildStatuses AS t
            USING (SELECT @IssueId AS IssueId, @Pipeline AS Pipeline) AS s
            ON t.IssueId = s.IssueId AND t.Pipeline = s.Pipeline
            WHEN MATCHED THEN
                UPDATE SET Status = @Status, Url = @Url, UpdatedUtc = SYSUTCDATETIME()
            WHEN NOT MATCHED THEN
                INSERT (IssueId, Pipeline, Status, Url, UpdatedUtc)
                VALUES (@IssueId, @Pipeline, @Status, @Url, SYSUTCDATETIME());
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@IssueId", issueId);
        command.Parameters.AddWithValue("@Pipeline", pipeline);
        command.Parameters.AddWithValue("@Status", status);
        command.Parameters.AddWithValue("@Url", url);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<IReadOnlyList<WebhookSubscription>> GetWebhookSubscriptionsAsync(int? projectId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT Id, ProjectId, EventType, TargetUrl, Secret, IsActive
            FROM WebhookSubscriptions
            WHERE (@ProjectId IS NULL OR ProjectId = @ProjectId OR ProjectId IS NULL)
              AND IsActive = 1
            ORDER BY Id;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@ProjectId", SqlDbType.Int).Value = projectId ?? (object)DBNull.Value;
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<WebhookSubscription>();
        while (await reader.ReadAsync())
        {
            result.Add(new WebhookSubscription
            {
                Id = reader.GetInt32(0),
                ProjectId = reader.IsDBNull(1) ? null : reader.GetInt32(1),
                EventType = reader.GetString(2),
                TargetUrl = reader.GetString(3),
                Secret = reader.GetString(4),
                IsActive = reader.GetBoolean(5)
            });
        }

        return result;
    }

    public async Task<int> CreateWebhookSubscriptionAsync(int? projectId, string eventType, string targetUrl, string secret)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            INSERT INTO WebhookSubscriptions (ProjectId, EventType, TargetUrl, Secret, IsActive, CreatedUtc)
            OUTPUT INSERTED.Id
            VALUES (@ProjectId, @EventType, @TargetUrl, @Secret, 1, SYSUTCDATETIME());
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@ProjectId", SqlDbType.Int).Value = projectId ?? (object)DBNull.Value;
        command.Parameters.AddWithValue("@EventType", eventType);
        command.Parameters.AddWithValue("@TargetUrl", targetUrl);
        command.Parameters.AddWithValue("@Secret", secret);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    public Task DispatchOutboundWebhooksAsync(string eventType, int? projectId, object payload)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var subscriptions = await GetWebhookSubscriptionsAsync(projectId);
                var matching = subscriptions
                    .Where(s => string.Equals(s.EventType, eventType, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(s.EventType, "*", StringComparison.Ordinal))
                    .ToList();

                foreach (var subscription in matching)
                {
                    try
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Post, subscription.TargetUrl)
                        {
                            Content = JsonContent.Create(new
                            {
                                eventType,
                                projectId,
                                payload,
                                secret = subscription.Secret
                            })
                        };
                        await WebhookHttpClient.SendAsync(request);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Outbound webhook failed for subscription {SubscriptionId}", subscription.Id);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "DispatchOutboundWebhooksAsync failed for event {EventType}", eventType);
            }
        });

        return Task.CompletedTask;
    }

    public async Task<int?> ValidateApiKeyAsync(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey) || apiKey.Length < 8)
        {
            return null;
        }

        var prefix = apiKey.Length <= 16 ? apiKey : apiKey[..16];
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT UserId, KeyHash FROM ApiKeys
            WHERE KeyPrefix = @Prefix AND IsRevoked = 0;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Prefix", prefix);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var userId = reader.GetInt32(0);
            var hash = reader.GetString(1);
            if (BCrypt.Net.BCrypt.Verify(apiKey, hash))
            {
                return userId;
            }
        }

        return null;
    }

    public async Task<string> CreateApiKeyAsync(int userId, string name)
    {
        var plainKey = "wo_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        var prefix = plainKey.Length <= 16 ? plainKey : plainKey[..16];
        var hash = BCrypt.Net.BCrypt.HashPassword(plainKey);

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            INSERT INTO ApiKeys (UserId, Name, KeyPrefix, KeyHash, IsRevoked, CreatedUtc)
            VALUES (@UserId, @Name, @KeyPrefix, @KeyHash, 0, SYSUTCDATETIME());
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@Name", name);
        command.Parameters.AddWithValue("@KeyPrefix", prefix);
        command.Parameters.AddWithValue("@KeyHash", hash);
        await command.ExecuteNonQueryAsync();

        return plainKey;
    }

    public async Task<bool> TryAcquireEditLockAsync(int issueId, string fieldName, int userId, TimeSpan ttl)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            DECLARE @Now DATETIME2(3) = SYSUTCDATETIME();
            DECLARE @Expires DATETIME2(3) = DATEADD(MILLISECOND, @TtlMs, @Now);

            IF EXISTS (
                SELECT 1 FROM IssueEditLocks
                WHERE IssueId = @IssueId AND FieldName = @FieldName
                  AND ExpiresUtc > @Now AND UserId <> @UserId)
                SELECT CAST(0 AS BIT);
            ELSE
            BEGIN
                MERGE IssueEditLocks AS t
                USING (SELECT @IssueId AS IssueId, @FieldName AS FieldName) AS s
                ON t.IssueId = s.IssueId AND t.FieldName = s.FieldName
                WHEN MATCHED THEN
                    UPDATE SET UserId = @UserId, ExpiresUtc = @Expires
                WHEN NOT MATCHED THEN
                    INSERT (IssueId, FieldName, UserId, ExpiresUtc, CreatedUtc)
                    VALUES (@IssueId, @FieldName, @UserId, @Expires, @Now);
                SELECT CAST(1 AS BIT);
            END;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@IssueId", issueId);
        command.Parameters.AddWithValue("@FieldName", fieldName);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@TtlMs", (int)ttl.TotalMilliseconds);
        return Convert.ToBoolean(await command.ExecuteScalarAsync());
    }

    public async Task ReleaseEditLockAsync(int issueId, string fieldName, int userId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            DELETE FROM IssueEditLocks
            WHERE IssueId = @IssueId AND FieldName = @FieldName AND UserId = @UserId;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@IssueId", issueId);
        command.Parameters.AddWithValue("@FieldName", fieldName);
        command.Parameters.AddWithValue("@UserId", userId);
        await command.ExecuteNonQueryAsync();
    }

    public async Task RenewEditLockAsync(int issueId, string fieldName, int userId, TimeSpan ttl)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            UPDATE IssueEditLocks
            SET ExpiresUtc = DATEADD(MILLISECOND, @TtlMs, SYSUTCDATETIME())
            WHERE IssueId = @IssueId AND FieldName = @FieldName AND UserId = @UserId
              AND ExpiresUtc > SYSUTCDATETIME();
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@IssueId", issueId);
        command.Parameters.AddWithValue("@FieldName", fieldName);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@TtlMs", (int)ttl.TotalMilliseconds);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<IssueEditLockInfo?> GetActiveEditLockAsync(int issueId, string fieldName)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT l.IssueId, l.FieldName, l.UserId, CONCAT(u.FirstName, N' ', u.LastName), l.ExpiresUtc
            FROM IssueEditLocks l
            INNER JOIN Users u ON u.Id = l.UserId
            WHERE l.IssueId = @IssueId AND l.FieldName = @FieldName AND l.ExpiresUtc > SYSUTCDATETIME();
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@IssueId", issueId);
        command.Parameters.AddWithValue("@FieldName", fieldName);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new IssueEditLockInfo
        {
            IssueId = reader.GetInt32(0),
            FieldName = reader.GetString(1),
            UserId = reader.GetInt32(2),
            UserDisplayName = reader.GetString(3),
            ExpiresUtc = reader.GetDateTime(4)
        };
    }

    public async Task<IReadOnlyList<AutomationRule>> GetAutomationRulesAsync(int projectId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT Id, ProjectId, Name, TriggerType, ConditionsJson, ActionsJson, IsActive
            FROM AutomationRules WHERE ProjectId = @ProjectId ORDER BY Name;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<AutomationRule>();
        while (await reader.ReadAsync())
        {
            result.Add(new AutomationRule
            {
                Id = reader.GetInt32(0),
                ProjectId = reader.GetInt32(1),
                Name = reader.GetString(2),
                TriggerType = reader.GetString(3),
                ConditionsJson = reader.GetString(4),
                ActionsJson = reader.GetString(5),
                IsActive = reader.GetBoolean(6)
            });
        }

        return result;
    }

    public async Task<int> CreateAutomationRuleAsync(
        int projectId, string name, string triggerType, string conditionsJson, string actionsJson)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            INSERT INTO AutomationRules (ProjectId, Name, TriggerType, ConditionsJson, ActionsJson, IsActive, CreatedUtc)
            OUTPUT INSERTED.Id
            VALUES (@ProjectId, @Name, @TriggerType, @ConditionsJson, @ActionsJson, 1, SYSUTCDATETIME());
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@ProjectId", projectId);
        command.Parameters.AddWithValue("@Name", name);
        command.Parameters.AddWithValue("@TriggerType", triggerType);
        command.Parameters.AddWithValue("@ConditionsJson", conditionsJson);
        command.Parameters.AddWithValue("@ActionsJson", actionsJson);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    public async Task ExecuteAutomationRulesAsync(int projectId, string triggerType, int issueId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string orgSql = "SELECT OrgId FROM Projects WHERE Id = @ProjectId AND IsActive = 1;";
        int? orgId;
        await using (var orgCmd = new SqlCommand(orgSql, connection))
        {
            orgCmd.Parameters.AddWithValue("@ProjectId", projectId);
            var orgObj = await orgCmd.ExecuteScalarAsync();
            if (orgObj is null or DBNull)
            {
                return;
            }

            orgId = Convert.ToInt32(orgObj);
        }

        if (orgId is null or <= 0
            || !await OrganizationHasFeatureAsync(orgId.Value, AppFeatureCodes.Automation))
        {
            return;
        }

        var rules = await GetAutomationRulesAsync(projectId);
        var activeRules = rules
            .Where(r => r.IsActive && string.Equals(r.TriggerType, triggerType, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (activeRules.Count == 0)
        {
            return;
        }

        const string issueSql = """
            SELECT Status, AssigneeUserId, IssueKey FROM Issues WHERE Id = @IssueId AND ProjectId = @ProjectId;
            """;
        await using var issueCmd = new SqlCommand(issueSql, connection);
        issueCmd.Parameters.AddWithValue("@IssueId", issueId);
        issueCmd.Parameters.AddWithValue("@ProjectId", projectId);
        await using var issueReader = await issueCmd.ExecuteReaderAsync();
        if (!await issueReader.ReadAsync())
        {
            return;
        }

        var currentStatus = issueReader.GetString(0);
        var assigneeUserId = issueReader.GetInt32(1);
        var issueKey = issueReader.GetString(2);
        await issueReader.CloseAsync();

        foreach (var rule in activeRules)
        {
            if (!AutomationConditionsMatch(rule.ConditionsJson, currentStatus))
            {
                continue;
            }

            await ExecuteAutomationActionsAsync(connection, issueId, issueKey, assigneeUserId, rule.ActionsJson);
        }
    }

    public async Task CreatePasswordResetTokenAsync(int userId, string tokenHash, DateTime expiresUtc)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            INSERT INTO PasswordResetTokens (UserId, TokenHash, ExpiresUtc, CreatedUtc)
            VALUES (@UserId, @TokenHash, @ExpiresUtc, SYSUTCDATETIME());
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@TokenHash", tokenHash);
        command.Parameters.AddWithValue("@ExpiresUtc", expiresUtc);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<int?> ValidatePasswordResetTokenAsync(string tokenHash)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT TOP 1 UserId FROM PasswordResetTokens
            WHERE TokenHash = @TokenHash AND UsedUtc IS NULL AND ExpiresUtc > SYSUTCDATETIME()
            ORDER BY Id DESC;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@TokenHash", tokenHash);
        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? null : Convert.ToInt32(result);
    }

    public async Task InvalidatePasswordResetTokensAsync(int userId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            UPDATE PasswordResetTokens
            SET UsedUtc = SYSUTCDATETIME()
            WHERE UserId = @UserId AND UsedUtc IS NULL;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@UserId", userId);
        await command.ExecuteNonQueryAsync();
    }

    public async Task ResetUserPasswordAsync(int userId, string newPassword)
    {
        if (userId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(userId));
        }

        var newPasswordTrimmed = newPassword?.Trim();
        if (string.IsNullOrEmpty(newPasswordTrimmed) || newPasswordTrimmed.Length < 8)
        {
            throw new InvalidOperationException("New password must be at least 8 characters.");
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string updateSql = """
            UPDATE Users
            SET PasswordHash = @PasswordHash,
                UpdatedUtc = SYSUTCDATETIME(),
                UpdatedBy = @UpdatedBy
            WHERE Id = @UserId AND IsActive = 1;
            """;

        await using var updateCmd = new SqlCommand(updateSql, connection);
        updateCmd.Parameters.AddWithValue("@PasswordHash", BCrypt.Net.BCrypt.HashPassword(newPasswordTrimmed));
        updateCmd.Parameters.AddWithValue("@UpdatedBy", userId);
        updateCmd.Parameters.AddWithValue("@UserId", userId);
        if (await updateCmd.ExecuteNonQueryAsync() != 1)
        {
            throw new InvalidOperationException("User was not found or is inactive.");
        }
    }

    public async Task SetUserTotpSecretAsync(int userId, string? secret)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = "UPDATE Users SET TotpSecret = @Secret, UpdatedUtc = SYSUTCDATETIME() WHERE Id = @UserId;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@Secret", SqlDbType.NVarChar, 128).Value = secret ?? (object)DBNull.Value;
        command.Parameters.AddWithValue("@UserId", userId);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<string?> GetUserTotpSecretAsync(int userId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = "SELECT TotpSecret FROM Users WHERE Id = @UserId;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@UserId", userId);
        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? null : (string)result;
    }

    public async Task SetUserBackupCodesAsync(int userId, string? codesJson)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = "UPDATE Users SET BackupCodesJson = @CodesJson, UpdatedUtc = SYSUTCDATETIME() WHERE Id = @UserId;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@CodesJson", SqlDbType.NVarChar, -1).Value = codesJson ?? (object)DBNull.Value;
        command.Parameters.AddWithValue("@UserId", userId);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<string?> GetUserBackupCodesAsync(int userId)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = "SELECT BackupCodesJson FROM Users WHERE Id = @UserId;";
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@UserId", userId);
        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? null : (string)result;
    }

    private static bool AutomationConditionsMatch(string conditionsJson, string currentStatus)
    {
        if (string.IsNullOrWhiteSpace(conditionsJson) || conditionsJson.Trim() is "{}" or "[]")
        {
            return true;
        }

        try
        {
            using var doc = JsonDocument.Parse(conditionsJson);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("status", out var statusProp)
                && statusProp.ValueKind == JsonValueKind.String)
            {
                return string.Equals(statusProp.GetString(), currentStatus, StringComparison.OrdinalIgnoreCase);
            }
        }
        catch (JsonException)
        {
            return true;
        }

        return true;
    }

    private async Task ExecuteAutomationActionsAsync(
        SqlConnection connection, int issueId, string issueKey, int assigneeUserId, string actionsJson)
    {
        if (string.IsNullOrWhiteSpace(actionsJson))
        {
            return;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(actionsJson);
        }
        catch (JsonException)
        {
            return;
        }

        using (doc)
        {
            var actionsElement = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement
                : doc.RootElement.TryGetProperty("actions", out var nested) ? nested : doc.RootElement;

            if (actionsElement.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var action in actionsElement.EnumerateArray())
        {
            if (!action.TryGetProperty("type", out var typeProp))
            {
                continue;
            }

            var type = typeProp.GetString()?.ToLowerInvariant();
            switch (type)
            {
                case "setstatus" when action.TryGetProperty("status", out var statusProp):
                    await using (var cmd = new SqlCommand(
                                     "UPDATE Issues SET Status = @Status, UpdatedUtc = SYSUTCDATETIME() WHERE Id = @IssueId;",
                                     connection))
                    {
                        cmd.Parameters.AddWithValue("@Status", statusProp.GetString() ?? IssueStatusExtensions.Done);
                        cmd.Parameters.AddWithValue("@IssueId", issueId);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    break;

                case "setassignee" when action.TryGetProperty("userId", out var userIdProp)
                                        && userIdProp.TryGetInt32(out var userId):
                    await using (var cmd = new SqlCommand(
                                     "UPDATE Issues SET AssigneeUserId = @UserId, UpdatedUtc = SYSUTCDATETIME() WHERE Id = @IssueId;",
                                     connection))
                    {
                        cmd.Parameters.AddWithValue("@UserId", userId);
                        cmd.Parameters.AddWithValue("@IssueId", issueId);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    assigneeUserId = userId;
                    break;

                case "notifyassignee":
                    var title = action.TryGetProperty("title", out var titleProp)
                        ? titleProp.GetString() ?? $"{issueKey} updated"
                        : $"{issueKey} updated";
                    var body = action.TryGetProperty("body", out var bodyProp)
                        ? bodyProp.GetString() ?? "An automation rule updated this work item."
                        : "An automation rule updated this work item.";
                    var url = $"/Issues/Details/{issueId}";
                    var notificationId = await InsertNotificationAsync(
                        assigneeUserId, "Automation", title, body, url, issueKey, null);
                    await DispatchNotificationAsync(new NotificationPayload(
                        assigneeUserId, "Automation", title, body, url, issueKey, null, notificationId));
                    break;
            }
        }
        }
    }
}
