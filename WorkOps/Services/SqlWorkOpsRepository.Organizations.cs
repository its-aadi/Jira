using System.Data;
using System.Security.Claims;
using WorkOps.Models;
using Microsoft.Data.SqlClient;

namespace WorkOps.Services;

public sealed partial class SqlWorkOpsRepository
{
    private async Task EnsureOrganizationsSchemaAsync(SqlConnection connection)
    {
        // Each ALTER TABLE ADD must live in its own batch. SQL Server compiles the
        // whole command before running it, so UPDATE/INSERT that mention OrgId
        // cannot share a batch with the ADD COLUMN that creates OrgId.
        const string tablesSql = """
            IF OBJECT_ID(N'dbo.Organizations', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.Organizations
                (
                    Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                    Name NVARCHAR(120) NOT NULL,
                    Domain NVARCHAR(100) NULL,
                    ContactEmail NVARCHAR(200) NOT NULL,
                    LogoUrl NVARCHAR(400) NULL,
                    Status NVARCHAR(20) NOT NULL CONSTRAINT DF_Organizations_Status DEFAULT (N'Pending'),
                    RejectionNote NVARCHAR(400) NULL,
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_Organizations_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    ApprovedUtc DATETIME2(3) NULL,
                    ApprovedBy INT NULL,
                    CONSTRAINT CK_Organizations_Status CHECK (Status IN (N'Pending', N'Active', N'Rejected', N'Suspended')),
                    CONSTRAINT FK_Organizations_ApprovedBy FOREIGN KEY (ApprovedBy) REFERENCES dbo.Users(Id)
                );
            END;

            IF OBJECT_ID(N'dbo.PendingOrgAdmins', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.PendingOrgAdmins
                (
                    OrganizationId INT NOT NULL PRIMARY KEY,
                    FirstName NVARCHAR(80) NOT NULL,
                    LastName NVARCHAR(80) NOT NULL,
                    Email NVARCHAR(200) NOT NULL,
                    PasswordHash NVARCHAR(255) NOT NULL,
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_PendingOrgAdmins_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT FK_PendingOrgAdmins_Organizations FOREIGN KEY (OrganizationId)
                        REFERENCES dbo.Organizations(Id) ON DELETE CASCADE
                );
                CREATE UNIQUE INDEX UX_PendingOrgAdmins_Email ON dbo.PendingOrgAdmins(Email);
            END;

            IF NOT EXISTS (SELECT 1 FROM dbo.Organizations WHERE Id = 1)
            BEGIN
                SET IDENTITY_INSERT dbo.Organizations ON;
                INSERT INTO dbo.Organizations (Id, Name, Domain, ContactEmail, Status, CreatedUtc, ApprovedUtc)
                VALUES (1, N'Default Organization', N'contecglobal.com', N'admin@contecglobal.com', N'Active', SYSUTCDATETIME(), SYSUTCDATETIME());
                SET IDENTITY_INSERT dbo.Organizations OFF;
            END;
            """;

        await ExecSchemaAsync(connection, tablesSql);

        await ExecSchemaAsync(connection, """
            IF COL_LENGTH(N'dbo.Users', N'OrgId') IS NULL
                ALTER TABLE dbo.Users ADD OrgId INT NULL;
            """);

        await ExecSchemaAsync(connection, """
            IF COL_LENGTH(N'dbo.Users', N'OrgId') IS NOT NULL
               AND NOT EXISTS (
                    SELECT 1 FROM sys.foreign_keys
                    WHERE name = N'FK_Users_Organizations' AND parent_object_id = OBJECT_ID(N'dbo.Users'))
                ALTER TABLE dbo.Users ADD CONSTRAINT FK_Users_Organizations
                    FOREIGN KEY (OrgId) REFERENCES dbo.Organizations(Id);

            UPDATE dbo.Users
            SET OrgId = 1
            WHERE OrgId IS NULL
              AND [Role] <> N'BusinessAdmin';
            """);

        await ExecSchemaAsync(connection, """
            IF COL_LENGTH(N'dbo.Projects', N'OrgId') IS NULL
                ALTER TABLE dbo.Projects ADD OrgId INT NULL;
            """);

        await ExecSchemaAsync(connection, """
            UPDATE dbo.Projects SET OrgId = 1 WHERE OrgId IS NULL;

            IF COL_LENGTH(N'dbo.Projects', N'OrgId') IS NOT NULL
                EXEC(N'ALTER TABLE dbo.Projects ALTER COLUMN OrgId INT NOT NULL;');

            IF COL_LENGTH(N'dbo.Projects', N'OrgId') IS NOT NULL
               AND NOT EXISTS (
                    SELECT 1 FROM sys.foreign_keys
                    WHERE name = N'FK_Projects_Organizations' AND parent_object_id = OBJECT_ID(N'dbo.Projects'))
                ALTER TABLE dbo.Projects ADD CONSTRAINT FK_Projects_Organizations
                    FOREIGN KEY (OrgId) REFERENCES dbo.Organizations(Id);
            """);

        await ExecSchemaAsync(connection, """
            IF NOT EXISTS (SELECT 1 FROM dbo.Users WHERE [Role] = N'BusinessAdmin')
            BEGIN
                INSERT INTO dbo.Users (FirstName, LastName, Designation, Email, PasswordHash, [Role], OrgId, IsActive, CreatedUtc)
                VALUES (
                    N'Business', N'Admin', N'Business Administrator',
                    N'business.admin@workops.local',
                    N'$2a$11$placeholder',
                    N'BusinessAdmin', NULL, 1, SYSUTCDATETIME());
            END;
            """);

        await ExecSchemaAsync(connection, """
            IF OBJECT_ID(N'dbo.AppFeatures', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.AppFeatures
                (
                    Code NVARCHAR(64) NOT NULL PRIMARY KEY,
                    Name NVARCHAR(120) NOT NULL,
                    [Description] NVARCHAR(400) NULL,
                    DefaultEnabled BIT NOT NULL CONSTRAINT DF_AppFeatures_DefaultEnabled DEFAULT (1),
                    IsActive BIT NOT NULL CONSTRAINT DF_AppFeatures_IsActive DEFAULT (1),
                    SortOrder INT NOT NULL CONSTRAINT DF_AppFeatures_SortOrder DEFAULT (0)
                );
            END;

            IF OBJECT_ID(N'dbo.OrgFeatureEntitlements', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.OrgFeatureEntitlements
                (
                    OrganizationId INT NOT NULL,
                    FeatureCode NVARCHAR(64) NOT NULL,
                    IsEnabled BIT NOT NULL CONSTRAINT DF_OrgFeatureEntitlements_IsEnabled DEFAULT (1),
                    UpdatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_OrgFeatureEntitlements_UpdatedUtc DEFAULT (SYSUTCDATETIME()),
                    UpdatedBy INT NULL,
                    CONSTRAINT PK_OrgFeatureEntitlements PRIMARY KEY (OrganizationId, FeatureCode),
                    CONSTRAINT FK_OrgFeatureEntitlements_Orgs FOREIGN KEY (OrganizationId)
                        REFERENCES dbo.Organizations(Id) ON DELETE CASCADE,
                    CONSTRAINT FK_OrgFeatureEntitlements_Features FOREIGN KEY (FeatureCode)
                        REFERENCES dbo.AppFeatures(Code),
                    CONSTRAINT FK_OrgFeatureEntitlements_Users FOREIGN KEY (UpdatedBy)
                        REFERENCES dbo.Users(Id)
                );
            END;

            MERGE dbo.AppFeatures AS t
            USING (VALUES
                (N'Timesheets', N'Timesheets', N'Time tracking and team timesheet views.', 1, 1, 10),
                (N'Trackers', N'Other trackers', N'Custom Excel-backed trackers.', 1, 1, 20),
                (N'SprintBoard', N'Sprint board', N'Scrum backlog and sprint board.', 1, 1, 30),
                (N'Integrations', N'Integrations', N'Project integrations and webhooks.', 0, 1, 40),
                (N'Reports', N'Reports', N'Project reports and analytics.', 1, 1, 50),
                (N'Automation', N'Automation', N'Project automation rules.', 0, 1, 60)
            ) AS s(Code, Name, [Description], DefaultEnabled, IsActive, SortOrder)
            ON t.Code = s.Code
            WHEN MATCHED THEN UPDATE SET
                t.Name = s.Name,
                t.[Description] = s.[Description],
                t.DefaultEnabled = s.DefaultEnabled,
                t.IsActive = s.IsActive,
                t.SortOrder = s.SortOrder
            WHEN NOT MATCHED THEN
                INSERT (Code, Name, [Description], DefaultEnabled, IsActive, SortOrder)
                VALUES (s.Code, s.Name, s.[Description], s.DefaultEnabled, s.IsActive, s.SortOrder);
            """);

        await ExecSchemaAsync(connection, """
            IF OBJECT_ID(N'dbo.SubscriptionPlans', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.SubscriptionPlans
                (
                    Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                    Code NVARCHAR(40) NOT NULL,
                    Name NVARCHAR(120) NOT NULL,
                    [Description] NVARCHAR(400) NULL,
                    IsActive BIT NOT NULL CONSTRAINT DF_SubscriptionPlans_IsActive DEFAULT (1),
                    SortOrder INT NOT NULL CONSTRAINT DF_SubscriptionPlans_SortOrder DEFAULT (0),
                    Tagline NVARCHAR(240) NULL,
                    PriceAmount NVARCHAR(40) NULL,
                    PricePeriod NVARCHAR(40) NULL,
                    SeatNote NVARCHAR(160) NULL,
                    IsFeatured BIT NOT NULL CONSTRAINT DF_SubscriptionPlans_IsFeatured DEFAULT (0),
                    BadgeText NVARCHAR(60) NULL,
                    CreatedUtc DATETIME2(3) NOT NULL CONSTRAINT DF_SubscriptionPlans_CreatedUtc DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT UX_SubscriptionPlans_Code UNIQUE (Code)
                );
            END;

            IF OBJECT_ID(N'dbo.PlanFeatures', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.PlanFeatures
                (
                    PlanId INT NOT NULL,
                    FeatureCode NVARCHAR(64) NOT NULL,
                    CONSTRAINT PK_PlanFeatures PRIMARY KEY (PlanId, FeatureCode),
                    CONSTRAINT FK_PlanFeatures_Plans FOREIGN KEY (PlanId)
                        REFERENCES dbo.SubscriptionPlans(Id) ON DELETE CASCADE,
                    CONSTRAINT FK_PlanFeatures_Features FOREIGN KEY (FeatureCode)
                        REFERENCES dbo.AppFeatures(Code)
                );
            END;
            """);

        await ExecSchemaAsync(connection, """
            IF COL_LENGTH(N'dbo.Organizations', N'PlanId') IS NULL
                ALTER TABLE dbo.Organizations ADD PlanId INT NULL;
            """);

        await ExecSchemaAsync(connection, """
            IF COL_LENGTH(N'dbo.SubscriptionPlans', N'Tagline') IS NULL
                ALTER TABLE dbo.SubscriptionPlans ADD Tagline NVARCHAR(240) NULL;
            IF COL_LENGTH(N'dbo.SubscriptionPlans', N'PriceAmount') IS NULL
                ALTER TABLE dbo.SubscriptionPlans ADD PriceAmount NVARCHAR(40) NULL;
            IF COL_LENGTH(N'dbo.SubscriptionPlans', N'PricePeriod') IS NULL
                ALTER TABLE dbo.SubscriptionPlans ADD PricePeriod NVARCHAR(40) NULL;
            IF COL_LENGTH(N'dbo.SubscriptionPlans', N'SeatNote') IS NULL
                ALTER TABLE dbo.SubscriptionPlans ADD SeatNote NVARCHAR(160) NULL;
            IF COL_LENGTH(N'dbo.SubscriptionPlans', N'IsFeatured') IS NULL
                ALTER TABLE dbo.SubscriptionPlans ADD IsFeatured BIT NOT NULL
                    CONSTRAINT DF_SubscriptionPlans_IsFeatured DEFAULT (0);
            IF COL_LENGTH(N'dbo.SubscriptionPlans', N'BadgeText') IS NULL
                ALTER TABLE dbo.SubscriptionPlans ADD BadgeText NVARCHAR(60) NULL;
            """);

        await ExecSchemaAsync(connection, """
            IF COL_LENGTH(N'dbo.Organizations', N'PlanId') IS NOT NULL
               AND NOT EXISTS (
                    SELECT 1 FROM sys.foreign_keys
                    WHERE name = N'FK_Organizations_SubscriptionPlans'
                      AND parent_object_id = OBJECT_ID(N'dbo.Organizations'))
                ALTER TABLE dbo.Organizations ADD CONSTRAINT FK_Organizations_SubscriptionPlans
                    FOREIGN KEY (PlanId) REFERENCES dbo.SubscriptionPlans(Id);
            """);

        await ExecSchemaAsync(connection, """
            MERGE dbo.SubscriptionPlans AS t
            USING (VALUES
                (N'Starter', N'Starter', N'Core delivery for smaller teams getting organized.', 1, 10,
                 N'Core delivery for smaller teams getting organized.', N'$0', N'/ month',
                 N'Up to 10 users Â· no credit card to register', 0, CAST(NULL AS NVARCHAR(60))),
                (N'Growth', N'Growth', N'Boards, sprints, and timesheets for active delivery teams.', 1, 20,
                 N'Boards, sprints, and timesheets for active delivery teams.', N'$9', N'/ user / month',
                 N'Unlimited users Â· billed monthly after approval', 1, N'Most popular'),
                (N'Enterprise', N'Enterprise', N'Full platform for larger orgs that need scale and control.', 1, 30,
                 N'Full platform for larger orgs that need scale and control.', N'Custom', N'pricing',
                 N'From $19 / user / month Â· volume discounts available', 0, CAST(NULL AS NVARCHAR(60)))
            ) AS s(Code, Name, [Description], IsActive, SortOrder, Tagline, PriceAmount, PricePeriod, SeatNote, IsFeatured, BadgeText)
            ON t.Code = s.Code
            WHEN MATCHED THEN UPDATE SET
                t.Name = s.Name,
                t.[Description] = s.[Description],
                t.IsActive = s.IsActive,
                t.SortOrder = s.SortOrder,
                t.Tagline = s.Tagline,
                t.PriceAmount = s.PriceAmount,
                t.PricePeriod = s.PricePeriod,
                t.SeatNote = s.SeatNote,
                t.IsFeatured = s.IsFeatured,
                t.BadgeText = s.BadgeText
            WHEN NOT MATCHED THEN
                INSERT (Code, Name, [Description], IsActive, SortOrder, Tagline, PriceAmount, PricePeriod, SeatNote, IsFeatured, BadgeText)
                VALUES (s.Code, s.Name, s.[Description], s.IsActive, s.SortOrder, s.Tagline, s.PriceAmount, s.PricePeriod, s.SeatNote, s.IsFeatured, s.BadgeText);

            ;WITH Desired AS (
                SELECT p.Id AS PlanId, f.FeatureCode
                FROM dbo.SubscriptionPlans p
                CROSS APPLY (
                    SELECT v.FeatureCode
                    FROM (VALUES
                        (N'Starter', N'Reports'),
                        (N'Growth', N'Timesheets'),
                        (N'Growth', N'Trackers'),
                        (N'Growth', N'SprintBoard'),
                        (N'Growth', N'Reports'),
                        (N'Enterprise', N'Timesheets'),
                        (N'Enterprise', N'Trackers'),
                        (N'Enterprise', N'SprintBoard'),
                        (N'Enterprise', N'Integrations'),
                        (N'Enterprise', N'Reports'),
                        (N'Enterprise', N'Automation')
                    ) AS v(PlanCode, FeatureCode)
                    WHERE v.PlanCode = p.Code
                ) f
                WHERE p.Code IN (N'Starter', N'Growth', N'Enterprise')
            )
            MERGE dbo.PlanFeatures AS t
            USING Desired AS s
            ON t.PlanId = s.PlanId AND t.FeatureCode = s.FeatureCode
            WHEN NOT MATCHED BY TARGET THEN
                INSERT (PlanId, FeatureCode) VALUES (s.PlanId, s.FeatureCode)
            WHEN NOT MATCHED BY SOURCE
                AND t.PlanId IN (SELECT Id FROM dbo.SubscriptionPlans WHERE Code IN (N'Starter', N'Growth', N'Enterprise'))
                THEN DELETE;
            """);

        // Backfill orgs without a plan to Growth; drop entitlement rows that merely
        // mirrored the plan so access resolves live (true admin overrides remain).
        await BackfillOrganizationPlansAsync(connection);
        await ExecSchemaAsync(connection, """
            DELETE e
            FROM dbo.OrgFeatureEntitlements e
            INNER JOIN dbo.Organizations o ON o.Id = e.OrganizationId
            LEFT JOIN dbo.PlanFeatures pf
                ON pf.PlanId = o.PlanId AND pf.FeatureCode = e.FeatureCode
            WHERE (pf.FeatureCode IS NOT NULL AND e.IsEnabled = 1)
               OR (pf.FeatureCode IS NULL AND e.IsEnabled = 0);
            """);

        // Ensure Business Admin password is Test@123 (re-hash if placeholder / first seed).
        const string baSql = """
            SELECT Id, PasswordHash FROM dbo.Users WHERE Email = N'business.admin@workops.local';
            """;
        await using var baCmd = new SqlCommand(baSql, connection);
        await using var reader = await baCmd.ExecuteReaderAsync();
        if (await reader.ReadAsync())
        {
            var baId = reader.GetInt32(0);
            var hash = reader.GetString(1);
            await reader.CloseAsync();
            var needsHash = hash.Contains("placeholder", StringComparison.OrdinalIgnoreCase);
            if (!needsHash)
            {
                try
                {
                    needsHash = !BCrypt.Net.BCrypt.Verify("Test@123", hash);
                }
                catch
                {
                    needsHash = true;
                }
            }

            if (needsHash)
            {
                const string upd = "UPDATE dbo.Users SET PasswordHash = @Hash WHERE Id = @Id;";
                await using var updCmd = new SqlCommand(upd, connection);
                updCmd.Parameters.AddWithValue("@Hash", BCrypt.Net.BCrypt.HashPassword("Test@123"));
                updCmd.Parameters.AddWithValue("@Id", baId);
                await updCmd.ExecuteNonQueryAsync();
            }
        }
    }

    private static async Task ExecSchemaAsync(SqlConnection connection, string sql)
    {
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private int? GetActorOrgId()
    {
        var http = _httpContextAccessor.HttpContext;
        var user = http?.User;
        if (user is null || user.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        var role = user.FindFirstValue(System.Security.Claims.ClaimTypes.Role);
        var isBa = string.Equals(role, UserRoles.BusinessAdmin, StringComparison.OrdinalIgnoreCase);

        // Platform Business Admin is never an org member. Only an explicit org-context
        // cookie (Enter org) grants temporary tenant scope.
        if (isBa)
        {
            if (http!.Request.Cookies.TryGetValue(AuthCookies.OrgContext, out var ctx)
                && int.TryParse(ctx, out var impersonated)
                && impersonated > 0)
            {
                return impersonated;
            }

            return null;
        }

        var orgClaim = user.FindFirstValue(JwtClaims.OrgId);
        if (string.IsNullOrWhiteSpace(orgClaim))
        {
            return null;
        }

        return int.TryParse(orgClaim, out var orgId) && orgId > 0 ? orgId : null;
    }

    /// <summary>
    /// Platform BA with no org context must not see tenant data.
    /// Null OrgId for BA means "no tenant", not "all tenants".
    /// </summary>
    private bool IsPlatformActorWithoutOrgScope()
        => IsActorBusinessAdmin() && GetActorOrgId() is null;

    private bool IsActorBusinessAdmin()
    {
        var user = _httpContextAccessor.HttpContext?.User;
        if (user is null)
        {
            return false;
        }

        return string.Equals(
            user.FindFirstValue(System.Security.Claims.ClaimTypes.Role),
            UserRoles.BusinessAdmin,
            StringComparison.OrdinalIgnoreCase);
    }

    public async Task<int> RegisterOrganizationAsync(OrgRegistrationInput input)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        var email = input.ContactEmail.Trim().ToLowerInvariant();
        var adminEmail = email; // contact email is also the pending admin login email

        if (input.PlanId <= 0 || !await IsActivePlanAsync(connection, null, input.PlanId))
        {
            throw new InvalidOperationException("Select a valid subscription plan.");
        }

        const string existsUser = "SELECT COUNT(*) FROM Users WHERE LOWER(Email) = @Email;";
        await using (var cmd = new SqlCommand(existsUser, connection))
        {
            cmd.Parameters.AddWithValue("@Email", adminEmail);
            if (Convert.ToInt32(await cmd.ExecuteScalarAsync()) > 0)
            {
                throw new InvalidOperationException("An account with this email already exists.");
            }
        }

        const string existsPending = "SELECT COUNT(*) FROM PendingOrgAdmins WHERE LOWER(Email) = @Email;";
        await using (var cmd = new SqlCommand(existsPending, connection))
        {
            cmd.Parameters.AddWithValue("@Email", adminEmail);
            if (Convert.ToInt32(await cmd.ExecuteScalarAsync()) > 0)
            {
                throw new InvalidOperationException("A registration with this email is already pending review.");
            }
        }

        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync();
        try
        {
            const string insertOrg = """
                INSERT INTO Organizations (Name, Domain, ContactEmail, Status, PlanId, CreatedUtc)
                OUTPUT INSERTED.Id
                VALUES (@Name, @Domain, @ContactEmail, N'Pending', @PlanId, SYSUTCDATETIME());
                """;

            int orgId;
            await using (var cmd = new SqlCommand(insertOrg, connection, tx))
            {
                cmd.Parameters.AddWithValue("@Name", input.Name.Trim());
                cmd.Parameters.AddWithValue("@Domain",
                    string.IsNullOrWhiteSpace(input.Domain) ? DBNull.Value : input.Domain.Trim());
                cmd.Parameters.AddWithValue("@ContactEmail", email);
                cmd.Parameters.AddWithValue("@PlanId", input.PlanId);
                orgId = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            }

            const string insertAdmin = """
                INSERT INTO PendingOrgAdmins (OrganizationId, FirstName, LastName, Email, PasswordHash, CreatedUtc)
                VALUES (@OrgId, @FirstName, @LastName, @Email, @PasswordHash, SYSUTCDATETIME());
                """;

            await using (var cmd = new SqlCommand(insertAdmin, connection, tx))
            {
                cmd.Parameters.AddWithValue("@OrgId", orgId);
                cmd.Parameters.AddWithValue("@FirstName", input.AdminFirstName.Trim());
                cmd.Parameters.AddWithValue("@LastName", input.AdminLastName.Trim());
                cmd.Parameters.AddWithValue("@Email", adminEmail);
                cmd.Parameters.AddWithValue("@PasswordHash", BCrypt.Net.BCrypt.HashPassword(input.Password));
                await cmd.ExecuteNonQueryAsync();
            }

            await tx.CommitAsync();
            return orgId;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task<IReadOnlyList<OrganizationListItem>> GetOrganizationsAsync(string? status = null)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT o.Id, o.Name, o.Domain, o.ContactEmail, o.Status, o.CreatedUtc, o.ApprovedUtc,
                   CONCAT(p.FirstName, N' ', p.LastName) AS PendingAdminName,
                   p.Email AS PendingAdminEmail,
                   o.PlanId, sp.Name, sp.Code
            FROM Organizations o
            LEFT JOIN PendingOrgAdmins p ON p.OrganizationId = o.Id
            LEFT JOIN SubscriptionPlans sp ON sp.Id = o.PlanId
            WHERE (@Status IS NULL OR o.Status = @Status)
            ORDER BY
                CASE o.Status
                    WHEN N'Pending' THEN 0
                    WHEN N'Active' THEN 1
                    WHEN N'Suspended' THEN 2
                    ELSE 3
                END,
                o.CreatedUtc DESC;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@Status", SqlDbType.NVarChar, 20).Value =
            string.IsNullOrWhiteSpace(status) ? DBNull.Value : status.Trim();

        var list = new List<OrganizationListItem>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(new OrganizationListItem
            {
                Id = reader.GetInt32(0),
                Name = reader.GetString(1),
                Domain = reader.IsDBNull(2) ? null : reader.GetString(2),
                ContactEmail = reader.GetString(3),
                Status = reader.GetString(4),
                CreatedUtc = reader.GetDateTime(5),
                ApprovedUtc = reader.IsDBNull(6) ? null : reader.GetDateTime(6),
                PendingAdminName = reader.IsDBNull(7) ? null : reader.GetString(7).Trim(),
                PendingAdminEmail = reader.IsDBNull(8) ? null : reader.GetString(8),
                PlanId = reader.IsDBNull(9) ? null : reader.GetInt32(9),
                PlanName = reader.IsDBNull(10) ? null : reader.GetString(10),
                PlanCode = reader.IsDBNull(11) ? null : reader.GetString(11)
            });
        }

        return list;
    }

    public async Task<OrganizationDetail?> GetOrganizationAsync(int organizationId)
    {
        if (organizationId <= 0)
        {
            return null;
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string metaSql = """
            SELECT o.Id, o.Name, o.Domain, o.ContactEmail, o.LogoUrl, o.Status, o.RejectionNote,
                   o.CreatedUtc, o.ApprovedUtc,
                   CONCAT(a.FirstName, N' ', a.LastName) AS ApprovedByName,
                   p.FirstName, p.LastName, p.Email,
                   o.PlanId, sp.Name, sp.Code
            FROM Organizations o
            LEFT JOIN Users a ON a.Id = o.ApprovedBy
            LEFT JOIN PendingOrgAdmins p ON p.OrganizationId = o.Id
            LEFT JOIN SubscriptionPlans sp ON sp.Id = o.PlanId
            WHERE o.Id = @Id;
            """;

        OrganizationDetail detail;
        await using (var cmd = new SqlCommand(metaSql, connection))
        {
            cmd.Parameters.AddWithValue("@Id", organizationId);
            await using var reader = await cmd.ExecuteReaderAsync();
            if (!await reader.ReadAsync())
            {
                return null;
            }

            detail = new OrganizationDetail
            {
                Id = reader.GetInt32(0),
                Name = reader.GetString(1),
                Domain = reader.IsDBNull(2) ? null : reader.GetString(2),
                ContactEmail = reader.GetString(3),
                LogoUrl = reader.IsDBNull(4) ? null : reader.GetString(4),
                Status = reader.GetString(5),
                RejectionNote = reader.IsDBNull(6) ? null : reader.GetString(6),
                CreatedUtc = reader.GetDateTime(7),
                ApprovedUtc = reader.IsDBNull(8) ? null : reader.GetDateTime(8),
                ApprovedByName = reader.IsDBNull(9) ? null : reader.GetString(9).Trim(),
                PendingAdminFirstName = reader.IsDBNull(10) ? null : reader.GetString(10),
                PendingAdminLastName = reader.IsDBNull(11) ? null : reader.GetString(11),
                PendingAdminEmail = reader.IsDBNull(12) ? null : reader.GetString(12),
                PlanId = reader.IsDBNull(13) ? null : reader.GetInt32(13),
                PlanName = reader.IsDBNull(14) ? null : reader.GetString(14),
                PlanCode = reader.IsDBNull(15) ? null : reader.GetString(15)
            };
        }

        var users = new List<UserListItem>();
        const string usersSql = """
            SELECT Id, LTRIM(RTRIM(CONCAT(FirstName, N' ', LastName))), Email, [Role], IsActive, CreatedUtc
            FROM Users
            WHERE OrgId = @OrgId
            ORDER BY CreatedUtc DESC;
            """;
        await using (var cmd = new SqlCommand(usersSql, connection))
        {
            cmd.Parameters.AddWithValue("@OrgId", organizationId);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                users.Add(new UserListItem
                {
                    Id = reader.GetInt32(0),
                    Name = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                    Email = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                    Role = reader.IsDBNull(3) ? UserRoles.DefaultRoleCode : reader.GetString(3),
                    IsActive = !reader.IsDBNull(4) && reader.GetBoolean(4),
                    CreatedUtc = reader.IsDBNull(5) ? DateTime.UtcNow : reader.GetDateTime(5)
                });
            }
        }

        var projects = new List<ProjectSummary>();
        const string projectsSql = """
            SELECT p.Id, p.[Key], p.[Name], p.[Description], p.DeliveryModel,
                   CONCAT(u.FirstName, N' ', u.LastName)
            FROM Projects p
            INNER JOIN Users u ON u.Id = p.LeadUserId
            WHERE p.OrgId = @OrgId AND p.IsActive = 1
            ORDER BY p.[Name];
            """;
        await using (var cmd = new SqlCommand(projectsSql, connection))
        {
            cmd.Parameters.AddWithValue("@OrgId", organizationId);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                projects.Add(new ProjectSummary
                {
                    Id = reader.GetInt32(0),
                    Key = reader.GetString(1),
                    Name = reader.GetString(2),
                    Description = reader.GetString(3),
                    DeliveryModel = reader.GetString(4),
                    Lead = reader.GetString(5)
                });
            }
        }

        return new OrganizationDetail
        {
            Id = detail.Id,
            Name = detail.Name,
            Domain = detail.Domain,
            ContactEmail = detail.ContactEmail,
            LogoUrl = detail.LogoUrl,
            Status = detail.Status,
            RejectionNote = detail.RejectionNote,
            CreatedUtc = detail.CreatedUtc,
            ApprovedUtc = detail.ApprovedUtc,
            ApprovedByName = detail.ApprovedByName,
            PendingAdminFirstName = detail.PendingAdminFirstName,
            PendingAdminLastName = detail.PendingAdminLastName,
            PendingAdminEmail = detail.PendingAdminEmail,
            PlanId = detail.PlanId,
            PlanName = detail.PlanName,
            PlanCode = detail.PlanCode,
            UserCount = users.Count,
            ProjectCount = projects.Count,
            Users = users,
            Projects = projects
        };
    }

    public async Task ApproveOrganizationAsync(int organizationId)
    {
        if (organizationId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(organizationId));
        }

        var actorUserId = GetActorUserId()
            ?? throw new InvalidOperationException("You must be signed in to approve an organization.");

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync();

        try
        {
            const string loadSql = """
                SELECT o.Status, o.PlanId, p.FirstName, p.LastName, p.Email, p.PasswordHash
                FROM Organizations o
                INNER JOIN PendingOrgAdmins p ON p.OrganizationId = o.Id
                WHERE o.Id = @Id;
                """;

            string status, firstName, lastName, email, passwordHash;
            int? planId;
            await using (var cmd = new SqlCommand(loadSql, connection, tx))
            {
                cmd.Parameters.AddWithValue("@Id", organizationId);
                await using var reader = await cmd.ExecuteReaderAsync();
                if (!await reader.ReadAsync())
                {
                    throw new InvalidOperationException("Organization not found or has no pending admin.");
                }

                status = reader.GetString(0);
                planId = reader.IsDBNull(1) ? null : reader.GetInt32(1);
                firstName = reader.GetString(2);
                lastName = reader.GetString(3);
                email = reader.GetString(4);
                passwordHash = reader.GetString(5);
            }

            if (!string.Equals(status, OrganizationStatuses.Pending, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Only pending organizations can be approved.");
            }

            if (planId is null or <= 0 || !await IsActivePlanAsync(connection, tx, planId.Value))
            {
                throw new InvalidOperationException("Organization must have a valid subscription plan before approval.");
            }

            const string existsUser = "SELECT COUNT(*) FROM Users WHERE LOWER(Email) = LOWER(@Email);";
            await using (var cmd = new SqlCommand(existsUser, connection, tx))
            {
                cmd.Parameters.AddWithValue("@Email", email);
                if (Convert.ToInt32(await cmd.ExecuteScalarAsync()) > 0)
                {
                    throw new InvalidOperationException("An account with the pending admin email already exists.");
                }
            }

            const string insertUser = """
                INSERT INTO Users (FirstName, LastName, Designation, Email, PasswordHash, [Role], OrgId, IsActive, CreatedUtc, CreatedBy)
                OUTPUT INSERTED.Id
                VALUES (@FirstName, @LastName, N'Administrator', @Email, @PasswordHash, N'Admin', @OrgId, 1, SYSUTCDATETIME(), @CreatedBy);
                """;

            int newUserId;
            await using (var cmd = new SqlCommand(insertUser, connection, tx))
            {
                cmd.Parameters.AddWithValue("@FirstName", firstName);
                cmd.Parameters.AddWithValue("@LastName", lastName);
                cmd.Parameters.AddWithValue("@Email", email.Trim().ToLowerInvariant());
                cmd.Parameters.AddWithValue("@PasswordHash", passwordHash);
                cmd.Parameters.AddWithValue("@OrgId", organizationId);
                cmd.Parameters.AddWithValue("@CreatedBy", actorUserId);
                newUserId = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            }

            const string selfAudit = "UPDATE Users SET CreatedBy = Id WHERE Id = @Id AND CreatedBy IS NULL;";
            await using (var cmd = new SqlCommand(selfAudit, connection, tx))
            {
                cmd.Parameters.AddWithValue("@Id", newUserId);
                await cmd.ExecuteNonQueryAsync();
            }

            const string updateOrg = """
                UPDATE Organizations
                SET Status = N'Active', ApprovedUtc = SYSUTCDATETIME(), ApprovedBy = @ApprovedBy, RejectionNote = NULL
                WHERE Id = @Id;
                """;
            await using (var cmd = new SqlCommand(updateOrg, connection, tx))
            {
                cmd.Parameters.AddWithValue("@Id", organizationId);
                cmd.Parameters.AddWithValue("@ApprovedBy", actorUserId);
                await cmd.ExecuteNonQueryAsync();
            }

            const string deletePending = "DELETE FROM PendingOrgAdmins WHERE OrganizationId = @Id;";
            await using (var cmd = new SqlCommand(deletePending, connection, tx))
            {
                cmd.Parameters.AddWithValue("@Id", organizationId);
                await cmd.ExecuteNonQueryAsync();
            }

            await ClearOrgFeatureOverridesCoreAsync(connection, tx, organizationId);

            await tx.CommitAsync();
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task RejectOrganizationAsync(int organizationId, string? rejectionNote)
    {
        if (organizationId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(organizationId));
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string sql = """
            UPDATE Organizations
            SET Status = N'Rejected',
                RejectionNote = @Note,
                ApprovedUtc = NULL,
                ApprovedBy = NULL
            WHERE Id = @Id AND Status = N'Pending';
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Id", organizationId);
        command.Parameters.AddWithValue("@Note",
            string.IsNullOrWhiteSpace(rejectionNote) ? DBNull.Value : rejectionNote.Trim());
        if (await command.ExecuteNonQueryAsync() != 1)
        {
            throw new InvalidOperationException("Organization not found or is not pending.");
        }

        const string deletePending = "DELETE FROM PendingOrgAdmins WHERE OrganizationId = @Id;";
        await using var del = new SqlCommand(deletePending, connection);
        del.Parameters.AddWithValue("@Id", organizationId);
        await del.ExecuteNonQueryAsync();
    }

    public async Task SetOrganizationStatusAsync(int organizationId, string status)
    {
        if (organizationId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(organizationId));
        }

        if (!string.Equals(status, OrganizationStatuses.Active, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(status, OrganizationStatuses.Suspended, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Status must be Active or Suspended.");
        }

        if (organizationId == 1 && string.Equals(status, OrganizationStatuses.Suspended, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The default organization cannot be suspended.");
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string sql = """
            UPDATE Organizations
            SET Status = @Status
            WHERE Id = @Id AND Status IN (N'Active', N'Suspended');
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Id", organizationId);
        command.Parameters.AddWithValue("@Status", status);
        if (await command.ExecuteNonQueryAsync() != 1)
        {
            throw new InvalidOperationException("Organization not found or cannot change status.");
        }
    }

    public async Task<UserLoginContext?> GetUserLoginContextByEmailAsync(string email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT u.Id, u.Email, u.[Role], u.OrgId, o.Status, o.Name
            FROM Users u
            LEFT JOIN Organizations o ON o.Id = u.OrgId
            WHERE LOWER(u.Email) = LOWER(@Email) AND u.IsActive = 1;
            """;

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Email", email.Trim());
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new UserLoginContext
        {
            UserId = reader.GetInt32(0),
            Email = reader.GetString(1),
            Role = reader.IsDBNull(2) ? UserRoles.DefaultRoleCode : reader.GetString(2),
            OrgId = reader.IsDBNull(3) ? null : reader.GetInt32(3),
            OrgStatus = reader.IsDBNull(4) ? null : reader.GetString(4),
            OrgName = reader.IsDBNull(5) ? null : reader.GetString(5)
        };
    }

    public async Task<IReadOnlyList<AppFeatureItem>> GetAppFeaturesAsync()
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT Code, Name, [Description], DefaultEnabled, IsActive
            FROM AppFeatures
            ORDER BY SortOrder, Name;
            """;

        var list = new List<AppFeatureItem>();
        await using var cmd = new SqlCommand(sql, connection);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(new AppFeatureItem
            {
                Code = reader.GetString(0),
                Name = reader.GetString(1),
                Description = reader.IsDBNull(2) ? null : reader.GetString(2),
                DefaultEnabled = reader.GetBoolean(3),
                IsActive = reader.GetBoolean(4)
            });
        }

        return list;
    }

    public async Task UpdateAppFeatureAsync(string code, bool defaultEnabled, bool isActive)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new ArgumentException("Feature code is required.", nameof(code));
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            UPDATE AppFeatures
            SET DefaultEnabled = @DefaultEnabled, IsActive = @IsActive
            WHERE Code = @Code;
            """;

        await using var cmd = new SqlCommand(sql, connection);
        cmd.Parameters.AddWithValue("@Code", code.Trim());
        cmd.Parameters.AddWithValue("@DefaultEnabled", defaultEnabled);
        cmd.Parameters.AddWithValue("@IsActive", isActive);
        if (await cmd.ExecuteNonQueryAsync() != 1)
        {
            throw new InvalidOperationException("Feature not found.");
        }
    }

    public async Task<IReadOnlyList<OrgFeatureEntitlementItem>> GetOrgFeatureEntitlementsAsync(int organizationId)
    {
        if (organizationId <= 0)
        {
            return [];
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT f.Code, f.Name, f.[Description], f.DefaultEnabled,
                   CASE WHEN pf.FeatureCode IS NOT NULL THEN CAST(1 AS BIT) ELSE CAST(0 AS BIT) END AS IncludedInPlan,
                   CASE
                       WHEN e.OrganizationId IS NOT NULL THEN e.IsEnabled
                       WHEN pf.FeatureCode IS NOT NULL THEN CAST(1 AS BIT)
                       ELSE CAST(0 AS BIT)
                   END AS IsEnabled,
                   CASE WHEN e.OrganizationId IS NOT NULL THEN N'Override' ELSE N'Plan' END AS Source
            FROM AppFeatures f
            LEFT JOIN Organizations o ON o.Id = @OrgId
            LEFT JOIN PlanFeatures pf
                ON pf.PlanId = o.PlanId AND pf.FeatureCode = f.Code
            LEFT JOIN OrgFeatureEntitlements e
                ON e.FeatureCode = f.Code AND e.OrganizationId = @OrgId
            WHERE f.IsActive = 1
            ORDER BY f.SortOrder, f.Name;
            """;

        var list = new List<OrgFeatureEntitlementItem>();
        await using var cmd = new SqlCommand(sql, connection);
        cmd.Parameters.AddWithValue("@OrgId", organizationId);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(new OrgFeatureEntitlementItem
            {
                FeatureCode = reader.GetString(0),
                FeatureName = reader.GetString(1),
                Description = reader.IsDBNull(2) ? null : reader.GetString(2),
                DefaultEnabled = reader.GetBoolean(3),
                IncludedInPlan = reader.GetBoolean(4),
                IsEnabled = reader.GetBoolean(5),
                Source = reader.GetString(6)
            });
        }

        return list;
    }

    public async Task SetOrgFeatureEntitlementAsync(int organizationId, string featureCode, bool isEnabled)
    {
        if (organizationId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(organizationId));
        }

        if (string.IsNullOrWhiteSpace(featureCode))
        {
            throw new ArgumentException("Feature code is required.", nameof(featureCode));
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        const string baselineSql = """
            SELECT CASE WHEN pf.FeatureCode IS NOT NULL THEN CAST(1 AS BIT) ELSE CAST(0 AS BIT) END
            FROM Organizations o
            LEFT JOIN PlanFeatures pf
                ON pf.PlanId = o.PlanId AND pf.FeatureCode = @FeatureCode
            WHERE o.Id = @OrgId;
            """;
        bool includedInPlan;
        await using (var baselineCmd = new SqlCommand(baselineSql, connection))
        {
            baselineCmd.Parameters.AddWithValue("@OrgId", organizationId);
            baselineCmd.Parameters.AddWithValue("@FeatureCode", featureCode.Trim());
            var baseline = await baselineCmd.ExecuteScalarAsync();
            if (baseline is null or DBNull)
            {
                throw new InvalidOperationException("Organization not found.");
            }

            includedInPlan = Convert.ToBoolean(baseline);
        }

        if (isEnabled == includedInPlan)
        {
            const string delete = """
                DELETE FROM OrgFeatureEntitlements
                WHERE OrganizationId = @OrgId AND FeatureCode = @FeatureCode;
                """;
            await using var deleteCmd = new SqlCommand(delete, connection);
            deleteCmd.Parameters.AddWithValue("@OrgId", organizationId);
            deleteCmd.Parameters.AddWithValue("@FeatureCode", featureCode.Trim());
            await deleteCmd.ExecuteNonQueryAsync();
            return;
        }

        const string sql = """
            MERGE OrgFeatureEntitlements AS t
            USING (SELECT @OrgId AS OrganizationId, @FeatureCode AS FeatureCode) AS s
            ON t.OrganizationId = s.OrganizationId AND t.FeatureCode = s.FeatureCode
            WHEN MATCHED THEN
                UPDATE SET IsEnabled = @IsEnabled, UpdatedUtc = SYSUTCDATETIME(), UpdatedBy = @UpdatedBy
            WHEN NOT MATCHED THEN
                INSERT (OrganizationId, FeatureCode, IsEnabled, UpdatedUtc, UpdatedBy)
                VALUES (@OrgId, @FeatureCode, @IsEnabled, SYSUTCDATETIME(), @UpdatedBy);
            """;

        await using var cmd = new SqlCommand(sql, connection);
        cmd.Parameters.AddWithValue("@OrgId", organizationId);
        cmd.Parameters.AddWithValue("@FeatureCode", featureCode.Trim());
        cmd.Parameters.AddWithValue("@IsEnabled", isEnabled);
        cmd.Parameters.Add("@UpdatedBy", SqlDbType.Int).Value = GetActorUserId() ?? (object)DBNull.Value;
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<bool> OrganizationHasFeatureAsync(int organizationId, string featureCode)
    {
        if (organizationId <= 0 || string.IsNullOrWhiteSpace(featureCode))
        {
            return false;
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT
                CASE
                    WHEN e.OrganizationId IS NOT NULL THEN e.IsEnabled
                    WHEN pf.FeatureCode IS NOT NULL THEN CAST(1 AS BIT)
                    ELSE CAST(0 AS BIT)
                END
            FROM AppFeatures f
            LEFT JOIN OrgFeatureEntitlements e
                ON e.FeatureCode = f.Code AND e.OrganizationId = @OrgId
            LEFT JOIN Organizations o ON o.Id = @OrgId
            LEFT JOIN PlanFeatures pf
                ON pf.PlanId = o.PlanId AND pf.FeatureCode = f.Code
            WHERE f.Code = @Code AND f.IsActive = 1;
            """;

        await using var cmd = new SqlCommand(sql, connection);
        cmd.Parameters.AddWithValue("@OrgId", organizationId);
        cmd.Parameters.AddWithValue("@Code", featureCode.Trim());
        var result = await cmd.ExecuteScalarAsync();
        return result is not null and not DBNull && Convert.ToBoolean(result);
    }

    public async Task<SubscriptionPlanItem?> GetRecommendedPlanForFeatureAsync(string featureCode)
    {
        if (string.IsNullOrWhiteSpace(featureCode))
        {
            return null;
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT TOP (1) p.Id, p.Code, p.Name, p.[Description], p.IsActive, p.SortOrder,
                   (SELECT COUNT(*) FROM PlanFeatures pf2 WHERE pf2.PlanId = p.Id) AS FeatureCount,
                   p.Tagline, p.PriceAmount, p.PricePeriod, p.SeatNote, p.IsFeatured, p.BadgeText
            FROM SubscriptionPlans p
            INNER JOIN PlanFeatures pf ON pf.PlanId = p.Id AND pf.FeatureCode = @Code
            WHERE p.IsActive = 1
            ORDER BY p.SortOrder, p.Name;
            """;

        await using var cmd = new SqlCommand(sql, connection);
        cmd.Parameters.AddWithValue("@Code", featureCode.Trim());
        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return ReadSubscriptionPlanItem(reader);
    }

    public async Task<IReadOnlyList<SubscriptionPlanItem>> GetSubscriptionPlansAsync(bool activeOnly = false)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string sql = """
            SELECT p.Id, p.Code, p.Name, p.[Description], p.IsActive, p.SortOrder,
                   (SELECT COUNT(*) FROM PlanFeatures pf WHERE pf.PlanId = p.Id) AS FeatureCount,
                   p.Tagline, p.PriceAmount, p.PricePeriod, p.SeatNote, p.IsFeatured, p.BadgeText
            FROM SubscriptionPlans p
            WHERE (@ActiveOnly = 0 OR p.IsActive = 1)
            ORDER BY p.SortOrder, p.Name;
            """;

        var list = new List<SubscriptionPlanItem>();
        await using (var cmd = new SqlCommand(sql, connection))
        {
            cmd.Parameters.AddWithValue("@ActiveOnly", activeOnly ? 1 : 0);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(ReadSubscriptionPlanItem(reader));
            }
        }

        if (list.Count == 0)
        {
            return list;
        }

        var featuresByPlan = await LoadPlanFeaturesMapAsync(connection, list.Select(p => p.Id));
        return list
            .Select(p => new SubscriptionPlanItem
            {
                Id = p.Id,
                Code = p.Code,
                Name = p.Name,
                Description = p.Description,
                IsActive = p.IsActive,
                SortOrder = p.SortOrder,
                FeatureCount = p.FeatureCount,
                Tagline = p.Tagline,
                PriceAmount = p.PriceAmount,
                PricePeriod = p.PricePeriod,
                SeatNote = p.SeatNote,
                IsFeatured = p.IsFeatured,
                BadgeText = p.BadgeText,
                Features = featuresByPlan.GetValueOrDefault(p.Id) ?? []
            })
            .ToList();
    }

    public async Task<SubscriptionPlanDetail?> GetSubscriptionPlanAsync(int planId)
    {
        if (planId <= 0)
        {
            return null;
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        const string planSql = """
            SELECT Id, Code, Name, [Description], IsActive, SortOrder,
                   Tagline, PriceAmount, PricePeriod, SeatNote, IsFeatured, BadgeText
            FROM SubscriptionPlans
            WHERE Id = @Id;
            """;

        string code, name;
        string? description, tagline, priceAmount, pricePeriod, seatNote, badgeText;
        bool isActive, isFeatured;
        int sortOrder;
        await using (var cmd = new SqlCommand(planSql, connection))
        {
            cmd.Parameters.AddWithValue("@Id", planId);
            await using var reader = await cmd.ExecuteReaderAsync();
            if (!await reader.ReadAsync())
            {
                return null;
            }

            code = reader.GetString(1);
            name = reader.GetString(2);
            description = reader.IsDBNull(3) ? null : reader.GetString(3);
            isActive = reader.GetBoolean(4);
            sortOrder = reader.GetInt32(5);
            tagline = reader.IsDBNull(6) ? null : reader.GetString(6);
            priceAmount = reader.IsDBNull(7) ? null : reader.GetString(7);
            pricePeriod = reader.IsDBNull(8) ? null : reader.GetString(8);
            seatNote = reader.IsDBNull(9) ? null : reader.GetString(9);
            isFeatured = !reader.IsDBNull(10) && reader.GetBoolean(10);
            badgeText = reader.IsDBNull(11) ? null : reader.GetString(11);
        }

        var featureCodes = new List<string>();
        const string pfSql = "SELECT FeatureCode FROM PlanFeatures WHERE PlanId = @PlanId;";
        await using (var cmd = new SqlCommand(pfSql, connection))
        {
            cmd.Parameters.AddWithValue("@PlanId", planId);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                featureCodes.Add(reader.GetString(0));
            }
        }

        var features = await GetAppFeaturesAsync();
        return new SubscriptionPlanDetail
        {
            Id = planId,
            Code = code,
            Name = name,
            Description = description,
            IsActive = isActive,
            SortOrder = sortOrder,
            Tagline = tagline,
            PriceAmount = priceAmount,
            PricePeriod = pricePeriod,
            SeatNote = seatNote,
            IsFeatured = isFeatured,
            BadgeText = badgeText,
            FeatureCodes = featureCodes,
            Features = features.Where(f => featureCodes.Contains(f.Code, StringComparer.OrdinalIgnoreCase)).ToList()
        };
    }

    public async Task<int> CreateSubscriptionPlanAsync(SubscriptionPlanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var code = input.Code.Trim();
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(input.Name))
        {
            throw new InvalidOperationException("Plan code and name are required.");
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync();

        try
        {
            const string insert = """
                INSERT INTO SubscriptionPlans
                    (Code, Name, [Description], IsActive, SortOrder, Tagline, PriceAmount, PricePeriod, SeatNote, IsFeatured, BadgeText)
                OUTPUT INSERTED.Id
                VALUES (@Code, @Name, @Description, @IsActive, @SortOrder, @Tagline, @PriceAmount, @PricePeriod, @SeatNote, @IsFeatured, @BadgeText);
                """;

            int planId;
            await using (var cmd = new SqlCommand(insert, connection, tx))
            {
                BindSubscriptionPlanParams(cmd, input, code);
                planId = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            }

            await SetPlanFeaturesCoreAsync(connection, tx, planId, input.FeatureCodes);
            await tx.CommitAsync();
            return planId;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task UpdateSubscriptionPlanAsync(int planId, SubscriptionPlanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (planId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(planId));
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync();

        try
        {
            const string update = """
                UPDATE SubscriptionPlans
                SET Code = @Code,
                    Name = @Name,
                    [Description] = @Description,
                    IsActive = @IsActive,
                    SortOrder = @SortOrder,
                    Tagline = @Tagline,
                    PriceAmount = @PriceAmount,
                    PricePeriod = @PricePeriod,
                    SeatNote = @SeatNote,
                    IsFeatured = @IsFeatured,
                    BadgeText = @BadgeText
                WHERE Id = @Id;
                """;

            await using (var cmd = new SqlCommand(update, connection, tx))
            {
                cmd.Parameters.AddWithValue("@Id", planId);
                BindSubscriptionPlanParams(cmd, input, input.Code.Trim());
                if (await cmd.ExecuteNonQueryAsync() != 1)
                {
                    throw new InvalidOperationException("Subscription plan not found.");
                }
            }

            await SetPlanFeaturesCoreAsync(connection, tx, planId, input.FeatureCodes);
            await tx.CommitAsync();
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task ApplyPlanEntitlementsAsync(int organizationId, int planId)
    {
        if (organizationId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(organizationId));
        }

        if (planId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(planId));
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync();
        try
        {
            if (!await IsActivePlanAsync(connection, tx, planId))
            {
                throw new InvalidOperationException("Subscription plan is missing or inactive.");
            }

            await ClearOrgFeatureOverridesCoreAsync(connection, tx, organizationId);
            await tx.CommitAsync();
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task SetOrganizationPlanAsync(int organizationId, int planId)
    {
        if (organizationId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(organizationId));
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ApplyAuditSessionContextAsync(connection);

        if (!await IsActivePlanAsync(connection, null, planId))
        {
            throw new InvalidOperationException("Select a valid active subscription plan.");
        }

        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync();
        try
        {
            const string update = "UPDATE Organizations SET PlanId = @PlanId WHERE Id = @Id;";
            await using (var cmd = new SqlCommand(update, connection, tx))
            {
                cmd.Parameters.AddWithValue("@PlanId", planId);
                cmd.Parameters.AddWithValue("@Id", organizationId);
                if (await cmd.ExecuteNonQueryAsync() != 1)
                {
                    throw new InvalidOperationException("Organization not found.");
                }
            }

            await ClearOrgFeatureOverridesCoreAsync(connection, tx, organizationId);
            await tx.CommitAsync();
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    private async Task BackfillOrganizationPlansAsync(SqlConnection connection)
    {
        const string findGrowth = "SELECT Id FROM SubscriptionPlans WHERE Code = N'Growth';";
        await using var findCmd = new SqlCommand(findGrowth, connection);
        var growthIdObj = await findCmd.ExecuteScalarAsync();
        if (growthIdObj is null or DBNull)
        {
            return;
        }

        var growthId = Convert.ToInt32(growthIdObj);
        const string orgSql = "SELECT Id FROM Organizations WHERE PlanId IS NULL;";
        var orgIds = new List<int>();
        await using (var cmd = new SqlCommand(orgSql, connection))
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                orgIds.Add(reader.GetInt32(0));
            }
        }

        foreach (var orgId in orgIds)
        {
            const string setPlan = "UPDATE Organizations SET PlanId = @PlanId WHERE Id = @Id AND PlanId IS NULL;";
            await using (var cmd = new SqlCommand(setPlan, connection))
            {
                cmd.Parameters.AddWithValue("@PlanId", growthId);
                cmd.Parameters.AddWithValue("@Id", orgId);
                await cmd.ExecuteNonQueryAsync();
            }

            await ClearOrgFeatureOverridesCoreAsync(connection, null, orgId);
        }
    }

    private static async Task<bool> IsActivePlanAsync(SqlConnection connection, SqlTransaction? tx, int planId)
    {
        const string sql = "SELECT COUNT(*) FROM SubscriptionPlans WHERE Id = @Id AND IsActive = 1;";
        await using var cmd = new SqlCommand(sql, connection, tx);
        cmd.Parameters.AddWithValue("@Id", planId);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync()) > 0;
    }

    private static async Task SetPlanFeaturesCoreAsync(
        SqlConnection connection,
        SqlTransaction tx,
        int planId,
        IEnumerable<string>? featureCodes)
    {
        var codes = (featureCodes ?? [])
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        const string delete = "DELETE FROM PlanFeatures WHERE PlanId = @PlanId;";
        await using (var cmd = new SqlCommand(delete, connection, tx))
        {
            cmd.Parameters.AddWithValue("@PlanId", planId);
            await cmd.ExecuteNonQueryAsync();
        }

        foreach (var code in codes)
        {
            const string insert = """
                INSERT INTO PlanFeatures (PlanId, FeatureCode)
                SELECT @PlanId, @FeatureCode
                WHERE EXISTS (SELECT 1 FROM AppFeatures WHERE Code = @FeatureCode AND IsActive = 1);
                """;
            await using var cmd = new SqlCommand(insert, connection, tx);
            cmd.Parameters.AddWithValue("@PlanId", planId);
            cmd.Parameters.AddWithValue("@FeatureCode", code);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task ClearOrgFeatureOverridesCoreAsync(
        SqlConnection connection,
        SqlTransaction? tx,
        int organizationId)
    {
        const string sql = "DELETE FROM OrgFeatureEntitlements WHERE OrganizationId = @OrgId;";
        await using var cmd = new SqlCommand(sql, connection, tx);
        cmd.Parameters.AddWithValue("@OrgId", organizationId);
        await cmd.ExecuteNonQueryAsync();
    }

    private static SubscriptionPlanItem ReadSubscriptionPlanItem(SqlDataReader reader)
    {
        return new SubscriptionPlanItem
        {
            Id = reader.GetInt32(0),
            Code = reader.GetString(1),
            Name = reader.GetString(2),
            Description = reader.IsDBNull(3) ? null : reader.GetString(3),
            IsActive = reader.GetBoolean(4),
            SortOrder = reader.GetInt32(5),
            FeatureCount = reader.GetInt32(6),
            Tagline = reader.IsDBNull(7) ? null : reader.GetString(7),
            PriceAmount = reader.IsDBNull(8) ? null : reader.GetString(8),
            PricePeriod = reader.IsDBNull(9) ? null : reader.GetString(9),
            SeatNote = reader.IsDBNull(10) ? null : reader.GetString(10),
            IsFeatured = !reader.IsDBNull(11) && reader.GetBoolean(11),
            BadgeText = reader.IsDBNull(12) ? null : reader.GetString(12)
        };
    }

    private static void BindSubscriptionPlanParams(SqlCommand cmd, SubscriptionPlanInput input, string code)
    {
        cmd.Parameters.AddWithValue("@Code", code);
        cmd.Parameters.AddWithValue("@Name", input.Name.Trim());
        cmd.Parameters.AddWithValue("@Description",
            string.IsNullOrWhiteSpace(input.Description) ? DBNull.Value : input.Description.Trim());
        cmd.Parameters.AddWithValue("@IsActive", input.IsActive);
        cmd.Parameters.AddWithValue("@SortOrder", input.SortOrder);
        cmd.Parameters.AddWithValue("@Tagline",
            string.IsNullOrWhiteSpace(input.Tagline) ? DBNull.Value : input.Tagline.Trim());
        cmd.Parameters.AddWithValue("@PriceAmount",
            string.IsNullOrWhiteSpace(input.PriceAmount) ? DBNull.Value : input.PriceAmount.Trim());
        cmd.Parameters.AddWithValue("@PricePeriod",
            string.IsNullOrWhiteSpace(input.PricePeriod) ? DBNull.Value : input.PricePeriod.Trim());
        cmd.Parameters.AddWithValue("@SeatNote",
            string.IsNullOrWhiteSpace(input.SeatNote) ? DBNull.Value : input.SeatNote.Trim());
        cmd.Parameters.AddWithValue("@IsFeatured", input.IsFeatured);
        cmd.Parameters.AddWithValue("@BadgeText",
            string.IsNullOrWhiteSpace(input.BadgeText) ? DBNull.Value : input.BadgeText.Trim());
    }

    private static async Task<Dictionary<int, List<AppFeatureItem>>> LoadPlanFeaturesMapAsync(
        SqlConnection connection,
        IEnumerable<int> planIds)
    {
        var ids = planIds.Distinct().Where(id => id > 0).ToList();
        var map = ids.ToDictionary(id => id, _ => new List<AppFeatureItem>());
        if (ids.Count == 0)
        {
            return map;
        }

        var idList = string.Join(",", ids);
        var sql = $"""
            SELECT pf.PlanId, f.Code, f.Name, f.[Description], f.DefaultEnabled, f.IsActive
            FROM PlanFeatures pf
            INNER JOIN AppFeatures f ON f.Code = pf.FeatureCode
            WHERE pf.PlanId IN ({idList}) AND f.IsActive = 1
            ORDER BY f.SortOrder, f.Name;
            """;

        await using var cmd = new SqlCommand(sql, connection);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var planId = reader.GetInt32(0);
            if (!map.TryGetValue(planId, out var list))
            {
                continue;
            }

            list.Add(new AppFeatureItem
            {
                Code = reader.GetString(1),
                Name = reader.GetString(2),
                Description = reader.IsDBNull(3) ? null : reader.GetString(3),
                DefaultEnabled = reader.GetBoolean(4),
                IsActive = reader.GetBoolean(5)
            });
        }

        return map;
    }
}
