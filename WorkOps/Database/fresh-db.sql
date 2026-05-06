/*
  WorkOps fresh database setup
  - Creates database if missing
  - Creates core tables with PK/FK constraints
  - Adds useful indexes and defaults
  - Seeds baseline data

  Run in SQL Server Management Studio as a single script.
*/

SET NOCOUNT ON;
GO

DECLARE @DatabaseName SYSNAME = N'WorkOpsDb';

IF DB_ID(@DatabaseName) IS NULL
BEGIN
    DECLARE @CreateDbSql NVARCHAR(MAX) = N'CREATE DATABASE [' + @DatabaseName + N'];';
    EXEC(@CreateDbSql);
END;
GO

USE [WorkOpsDb];
GO

/* Drop child-first for repeatable execution */
IF OBJECT_ID(N'dbo.TR_Users_Audit', N'TR') IS NOT NULL DROP TRIGGER dbo.TR_Users_Audit;
IF OBJECT_ID(N'dbo.TR_Projects_Audit', N'TR') IS NOT NULL DROP TRIGGER dbo.TR_Projects_Audit;
IF OBJECT_ID(N'dbo.TR_Issues_Audit', N'TR') IS NOT NULL DROP TRIGGER dbo.TR_Issues_Audit;
IF OBJECT_ID(N'dbo.TR_Comments_Audit', N'TR') IS NOT NULL DROP TRIGGER dbo.TR_Comments_Audit;
IF OBJECT_ID(N'dbo.AuditEvents', N'U') IS NOT NULL DROP TABLE dbo.AuditEvents;
IF OBJECT_ID(N'dbo.IssueAttachments', N'U') IS NOT NULL DROP TABLE dbo.IssueAttachments;
IF OBJECT_ID(N'dbo.Comments', N'U') IS NOT NULL DROP TABLE dbo.Comments;
IF OBJECT_ID(N'dbo.IssueParentLinks', N'U') IS NOT NULL DROP TABLE dbo.IssueParentLinks;
IF OBJECT_ID(N'dbo.UserSessions', N'U') IS NOT NULL DROP TABLE dbo.UserSessions;
IF OBJECT_ID(N'dbo.Issues', N'U') IS NOT NULL DROP TABLE dbo.Issues;
IF OBJECT_ID(N'dbo.Projects', N'U') IS NOT NULL DROP TABLE dbo.Projects;
IF OBJECT_ID(N'dbo.Users', N'U') IS NOT NULL DROP TABLE dbo.Users;
IF OBJECT_ID(N'dbo.RolePermissions', N'U') IS NOT NULL DROP TABLE dbo.RolePermissions;
IF OBJECT_ID(N'dbo.Permissions', N'U') IS NOT NULL DROP TABLE dbo.Permissions;
IF OBJECT_ID(N'dbo.Roles', N'U') IS NOT NULL DROP TABLE dbo.Roles;
GO

CREATE TABLE dbo.Roles
(
    [Code]        NVARCHAR(20)      NOT NULL,
    [Name]        NVARCHAR(100)     NOT NULL,
    [Description] NVARCHAR(400)     NULL,
    IsSystemRole  BIT               NOT NULL CONSTRAINT DF_Roles_IsSystemRole DEFAULT (1),
    CONSTRAINT PK_Roles PRIMARY KEY CLUSTERED ([Code])
);
GO

CREATE TABLE dbo.Permissions
(
    [Code]        NVARCHAR(64)      NOT NULL,
    [Description] NVARCHAR(400)     NULL,
    CONSTRAINT PK_Permissions PRIMARY KEY CLUSTERED ([Code])
);
GO

CREATE TABLE dbo.RolePermissions
(
    RoleCode        NVARCHAR(20) NOT NULL,
    PermissionCode  NVARCHAR(64) NOT NULL,
    CONSTRAINT PK_RolePermissions PRIMARY KEY CLUSTERED (RoleCode, PermissionCode),
    CONSTRAINT FK_RolePermissions_Roles FOREIGN KEY (RoleCode) REFERENCES dbo.Roles ([Code]),
    CONSTRAINT FK_RolePermissions_Permissions FOREIGN KEY (PermissionCode) REFERENCES dbo.Permissions ([Code])
);
GO

CREATE TABLE dbo.Users
(
    Id            INT IDENTITY(1,1) NOT NULL,
    FirstName     NVARCHAR(80)      NOT NULL,
    LastName      NVARCHAR(80)      NOT NULL,
    Email         NVARCHAR(200)     NOT NULL,
    PasswordHash  NVARCHAR(255)     NOT NULL,
    [Role]        NVARCHAR(20)      NOT NULL CONSTRAINT DF_Users_Role DEFAULT (N'ReadOnly'),
    IsActive      BIT               NOT NULL CONSTRAINT DF_Users_IsActive DEFAULT (1),
    CreatedUtc    DATETIME2(3)      NOT NULL CONSTRAINT DF_Users_CreatedUtc DEFAULT (SYSUTCDATETIME()),
    UpdatedUtc    DATETIME2(3)      NOT NULL CONSTRAINT DF_Users_UpdatedUtc DEFAULT (SYSUTCDATETIME()),
    CreatedBy     INT               NULL,
    UpdatedBy     INT               NULL,
    CONSTRAINT PK_Users PRIMARY KEY CLUSTERED (Id),
    CONSTRAINT UQ_Users_Email UNIQUE (Email),
    CONSTRAINT FK_Users_Roles FOREIGN KEY ([Role]) REFERENCES dbo.Roles ([Code]),
    CONSTRAINT FK_Users_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES dbo.Users (Id),
    CONSTRAINT FK_Users_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES dbo.Users (Id)
);
GO

CREATE TABLE dbo.Projects
(
    Id             INT IDENTITY(1,1) NOT NULL,
    [Key]          NVARCHAR(16)      NOT NULL,
    [Name]         NVARCHAR(120)     NOT NULL,
    [Description]  NVARCHAR(400)     NOT NULL,
    LeadUserId     INT               NOT NULL,
    DeliveryModel  NVARCHAR(24)      NOT NULL CONSTRAINT DF_Projects_DeliveryModel DEFAULT (N'Kanban'),
    IsActive       BIT               NOT NULL CONSTRAINT DF_Projects_IsActive DEFAULT (1),
    CreatedUtc     DATETIME2(3)      NOT NULL CONSTRAINT DF_Projects_CreatedUtc DEFAULT (SYSUTCDATETIME()),
    UpdatedUtc     DATETIME2(3)      NOT NULL CONSTRAINT DF_Projects_UpdatedUtc DEFAULT (SYSUTCDATETIME()),
    CreatedBy      INT               NULL,
    UpdatedBy      INT               NULL,
    CONSTRAINT PK_Projects PRIMARY KEY CLUSTERED (Id),
    CONSTRAINT UQ_Projects_Key UNIQUE ([Key]),
    CONSTRAINT FK_Projects_Users_LeadUserId FOREIGN KEY (LeadUserId) REFERENCES dbo.Users(Id),
    CONSTRAINT FK_Projects_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES dbo.Users (Id),
    CONSTRAINT FK_Projects_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES dbo.Users (Id),
    CONSTRAINT CK_Projects_DeliveryModel CHECK (DeliveryModel IN (N'Waterfall', N'Scrum', N'Kanban', N'Hybrid', N'Agile'))
);
GO

CREATE TABLE dbo.UserProjectRights
(
    UserId      INT            NOT NULL,
    ProjectId   INT            NOT NULL,
    CreatedUtc  DATETIME2(3)   NOT NULL CONSTRAINT DF_UserProjectRights_CreatedUtc DEFAULT (SYSUTCDATETIME()),
    CreatedBy   INT            NULL,
    CONSTRAINT PK_UserProjectRights PRIMARY KEY CLUSTERED (UserId, ProjectId),
    CONSTRAINT FK_UserProjectRights_User FOREIGN KEY (UserId) REFERENCES dbo.Users(Id) ON DELETE CASCADE,
    CONSTRAINT FK_UserProjectRights_Project FOREIGN KEY (ProjectId) REFERENCES dbo.Projects(Id) ON DELETE CASCADE,
    CONSTRAINT FK_UserProjectRights_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES dbo.Users(Id)
);
GO

CREATE TABLE dbo.Issues
(
    Id               INT IDENTITY(1,1) NOT NULL,
    ProjectId        INT               NOT NULL,
    IssueKey         NVARCHAR(24)      NOT NULL,
    Title            NVARCHAR(140)     NOT NULL,
    Summary          NVARCHAR(240)     NOT NULL,
    [Description]    NVARCHAR(MAX)     NOT NULL,
    IssueType        NVARCHAR(24)      NOT NULL,
    Priority         NVARCHAR(24)      NOT NULL,
    [Status]         NVARCHAR(24)      NOT NULL,
    AssigneeUserId   INT               NOT NULL,
    ReporterUserId   INT               NOT NULL,
    StoryPoints      INT               NULL,
    StartDate        DATE              NULL,
    EndDate          DATE              NULL,
    CreatedUtc       DATETIME2(3)      NOT NULL CONSTRAINT DF_Issues_CreatedUtc DEFAULT (SYSUTCDATETIME()),
    UpdatedUtc       DATETIME2(3)      NOT NULL CONSTRAINT DF_Issues_UpdatedUtc DEFAULT (SYSUTCDATETIME()),
    CreatedBy        INT               NULL,
    UpdatedBy        INT               NULL,
    CONSTRAINT PK_Issues PRIMARY KEY CLUSTERED (Id),
    CONSTRAINT UQ_Issues_IssueKey UNIQUE (IssueKey),
    CONSTRAINT FK_Issues_Projects_ProjectId FOREIGN KEY (ProjectId) REFERENCES dbo.Projects(Id),
    CONSTRAINT FK_Issues_Users_AssigneeUserId FOREIGN KEY (AssigneeUserId) REFERENCES dbo.Users(Id),
    CONSTRAINT FK_Issues_Users_ReporterUserId FOREIGN KEY (ReporterUserId) REFERENCES dbo.Users(Id),
    CONSTRAINT FK_Issues_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES dbo.Users (Id),
    CONSTRAINT FK_Issues_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES dbo.Users (Id),
    CONSTRAINT CK_Issues_Status CHECK ([Status] IN (N'Backlog', N'InProgress', N'InReview', N'Done')),
    CONSTRAINT CK_Issues_Priority CHECK (Priority IN (N'Low', N'Medium', N'High')),
    CONSTRAINT CK_Issues_IssueType CHECK (IssueType IN (N'Story', N'Task', N'Bug', N'Epic')),
    CONSTRAINT CK_Issues_StoryPoints CHECK (StoryPoints IS NULL OR StoryPoints BETWEEN 0 AND 50),
    CONSTRAINT CK_Issues_DateRange CHECK (StartDate IS NULL OR EndDate IS NULL OR StartDate <= EndDate)
);
GO

CREATE TABLE dbo.IssueParentLinks
(
    ChildIssueId  INT            NOT NULL,
    ParentIssueId INT            NOT NULL,
    CreatedUtc    DATETIME2(3)  NOT NULL CONSTRAINT DF_IssueParentLinks_Created DEFAULT (SYSUTCDATETIME()),
    UpdatedUtc    DATETIME2(3)  NOT NULL CONSTRAINT DF_IssueParentLinks_Updated DEFAULT (SYSUTCDATETIME()),
    CreatedBy     INT            NULL,
    UpdatedBy     INT            NULL,
    CONSTRAINT PK_IssueParentLinks PRIMARY KEY (ChildIssueId),
    CONSTRAINT FK_IssueParentLinks_Child  FOREIGN KEY (ChildIssueId)  REFERENCES dbo.Issues (Id) ON DELETE CASCADE,
    CONSTRAINT FK_IssueParentLinks_Parent FOREIGN KEY (ParentIssueId) REFERENCES dbo.Issues (Id) ON DELETE NO ACTION,
    CONSTRAINT FK_IssueParentLinks_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES dbo.Users (Id),
    CONSTRAINT FK_IssueParentLinks_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES dbo.Users (Id)
);
GO

CREATE NONCLUSTERED INDEX IX_IssueParentLinks_Parent ON dbo.IssueParentLinks(ParentIssueId);
GO

CREATE TABLE dbo.Comments
(
    Id            INT IDENTITY(1,1) NOT NULL,
    IssueId       INT               NOT NULL,
    AuthorUserId  INT               NOT NULL,
    Body          NVARCHAR(MAX)     NOT NULL,
    CreatedUtc    DATETIME2(3)      NOT NULL CONSTRAINT DF_Comments_CreatedUtc DEFAULT (SYSUTCDATETIME()),
    UpdatedUtc    DATETIME2(3)      NOT NULL CONSTRAINT DF_Comments_UpdatedUtc DEFAULT (SYSUTCDATETIME()),
    CreatedBy     INT               NULL,
    UpdatedBy     INT               NULL,
    CONSTRAINT PK_Comments PRIMARY KEY CLUSTERED (Id),
    CONSTRAINT FK_Comments_Issues_IssueId FOREIGN KEY (IssueId) REFERENCES dbo.Issues(Id),
    CONSTRAINT FK_Comments_Users_AuthorUserId FOREIGN KEY (AuthorUserId) REFERENCES dbo.Users(Id),
    CONSTRAINT FK_Comments_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES dbo.Users (Id),
    CONSTRAINT FK_Comments_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES dbo.Users (Id)
);
GO

CREATE TABLE dbo.IssueAttachments
(
    Id               INT IDENTITY(1,1) NOT NULL,
    IssueId          INT               NOT NULL,
    FileName         NVARCHAR(260)     NOT NULL,
    ContentType      NVARCHAR(120)     NOT NULL,
    FileSizeBytes    BIGINT            NOT NULL,
    Content          VARBINARY(MAX)    NOT NULL,
    UploadedByUserId INT               NOT NULL,
    CreatedUtc       DATETIME2(3)      NOT NULL CONSTRAINT DF_IssueAttachments_CreatedUtc DEFAULT (SYSUTCDATETIME()),
    UpdatedUtc       DATETIME2(3)      NOT NULL CONSTRAINT DF_IssueAttachments_UpdatedUtc DEFAULT (SYSUTCDATETIME()),
    CreatedBy        INT               NULL,
    UpdatedBy        INT               NULL,
    CONSTRAINT PK_IssueAttachments PRIMARY KEY CLUSTERED (Id),
    CONSTRAINT FK_IssueAttachments_Issues_IssueId FOREIGN KEY (IssueId) REFERENCES dbo.Issues(Id) ON DELETE CASCADE,
    CONSTRAINT FK_IssueAttachments_Users_UploadedByUserId FOREIGN KEY (UploadedByUserId) REFERENCES dbo.Users(Id),
    CONSTRAINT FK_IssueAttachments_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES dbo.Users (Id),
    CONSTRAINT FK_IssueAttachments_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES dbo.Users (Id)
);
GO

/* Audit tables */
CREATE TABLE dbo.AuditEvents
(
    Id             BIGINT IDENTITY(1,1) NOT NULL,
    EntityType     NVARCHAR(32)         NOT NULL,      -- User, Project, Issue, Comment
    EntityId       INT                  NOT NULL,
    ActionType     NVARCHAR(16)         NOT NULL,      -- Create, Update, Delete, StatusChange, Login
    ActorUserId    INT                  NULL,          -- null for system/background actions
    Description    NVARCHAR(400)        NULL,
    FieldName      NVARCHAR(128)        NULL,
    OldValue       NVARCHAR(MAX)        NULL,
    NewValue       NVARCHAR(MAX)        NULL,
    CorrelationId  UNIQUEIDENTIFIER     NULL,
    IpAddress      NVARCHAR(64)         NULL,
    UserAgent      NVARCHAR(256)        NULL,
    CreatedUtc     DATETIME2(3)         NOT NULL CONSTRAINT DF_AuditEvents_CreatedUtc DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT PK_AuditEvents PRIMARY KEY CLUSTERED (Id),
    CONSTRAINT FK_AuditEvents_Users_ActorUserId FOREIGN KEY (ActorUserId) REFERENCES dbo.Users(Id),
    CONSTRAINT CK_AuditEvents_EntityType CHECK (EntityType IN (N'User', N'Project', N'Issue', N'Comment')),
    CONSTRAINT CK_AuditEvents_ActionType CHECK (ActionType IN (N'Create', N'Update', N'Delete', N'StatusChange', N'Login'))
);
GO

CREATE TABLE dbo.UserSessions
(
    Id                 UNIQUEIDENTIFIER  NOT NULL,
    UserId             INT               NOT NULL,
    RefreshTokenHash   NVARCHAR(128)     NOT NULL,
    LastActivityUtc    DATETIME2(3)      NOT NULL,
    CreatedUtc         DATETIME2(3)      NOT NULL CONSTRAINT DF_UserSessions_CreatedUtc DEFAULT (SYSUTCDATETIME()),
    UpdatedUtc         DATETIME2(3)      NOT NULL CONSTRAINT DF_UserSessions_UpdatedUtc DEFAULT (SYSUTCDATETIME()),
    RevokedUtc         DATETIME2(3)      NULL,
    UserAgent          NVARCHAR(256)     NULL,
    IpAddress          NVARCHAR(64)      NULL,
    CreatedBy          INT               NULL,
    UpdatedBy          INT               NULL,
    CONSTRAINT PK_UserSessions PRIMARY KEY CLUSTERED (Id),
    CONSTRAINT FK_UserSessions_Users FOREIGN KEY (UserId) REFERENCES dbo.Users(Id),
    CONSTRAINT FK_UserSessions_Users_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES dbo.Users (Id),
    CONSTRAINT FK_UserSessions_Users_UpdatedBy FOREIGN KEY (UpdatedBy) REFERENCES dbo.Users (Id)
);
GO

CREATE INDEX IX_UserSessions_UserId ON dbo.UserSessions(UserId);
GO

/* Audit triggers */
CREATE TRIGGER dbo.TR_Users_Audit
ON dbo.Users
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @Events TABLE (AuditEventId BIGINT NOT NULL, EntityId INT NOT NULL, ActionType NVARCHAR(16) NOT NULL);

    INSERT INTO dbo.AuditEvents (EntityType, EntityId, ActionType, ActorUserId, [Description], CreatedUtc)
    OUTPUT INSERTED.Id, INSERTED.EntityId, INSERTED.ActionType INTO @Events(AuditEventId, EntityId, ActionType)
    SELECT
        N'User',
        src.EntityId,
        src.ActionType,
        NULL,
        src.[Description],
        SYSUTCDATETIME()
    FROM
    (
        SELECT i.Id AS EntityId, N'Create' AS ActionType, N'User created.' AS [Description]
        FROM inserted i
        LEFT JOIN deleted d ON d.Id = i.Id
        WHERE d.Id IS NULL
        UNION ALL
        SELECT d.Id AS EntityId, N'Delete' AS ActionType, N'User deleted.' AS [Description]
        FROM deleted d
        LEFT JOIN inserted i ON i.Id = d.Id
        WHERE i.Id IS NULL
        UNION ALL
        SELECT i.Id AS EntityId, N'Update' AS ActionType, N'User updated.' AS [Description]
        FROM inserted i
        INNER JOIN deleted d ON d.Id = i.Id
    ) src;

    INSERT INTO dbo.AuditEvents (EntityType, EntityId, ActionType, ActorUserId, [Description], CreatedUtc, FieldName, OldValue, NewValue)
    SELECT
        N'User',
        e.EntityId,
        e.ActionType,
        NULL,
        N'User fields changed.',
        SYSUTCDATETIME(),
        x.FieldName,
        x.OldValue,
        x.NewValue
    FROM inserted i
    INNER JOIN deleted d ON d.Id = i.Id
    INNER JOIN @Events e ON e.EntityId = i.Id AND e.ActionType = N'Update'
    CROSS APPLY
    (
        VALUES
            (N'FirstName', CONVERT(NVARCHAR(MAX), d.FirstName), CONVERT(NVARCHAR(MAX), i.FirstName)),
            (N'LastName', CONVERT(NVARCHAR(MAX), d.LastName), CONVERT(NVARCHAR(MAX), i.LastName)),
            (N'Email', CONVERT(NVARCHAR(MAX), d.Email), CONVERT(NVARCHAR(MAX), i.Email)),
            (N'PasswordHash', CONVERT(NVARCHAR(MAX), d.PasswordHash), CONVERT(NVARCHAR(MAX), i.PasswordHash)),
            (N'IsActive', CONVERT(NVARCHAR(MAX), d.IsActive), CONVERT(NVARCHAR(MAX), i.IsActive)),
            (N'CreatedBy', CONVERT(NVARCHAR(MAX), d.CreatedBy), CONVERT(NVARCHAR(MAX), i.CreatedBy)),
            (N'UpdatedBy', CONVERT(NVARCHAR(MAX), d.UpdatedBy), CONVERT(NVARCHAR(MAX), i.UpdatedBy)),
            (N'CreatedUtc', CONVERT(NVARCHAR(MAX), d.CreatedUtc, 127), CONVERT(NVARCHAR(MAX), i.CreatedUtc, 127)),
            (N'UpdatedUtc', CONVERT(NVARCHAR(MAX), d.UpdatedUtc, 127), CONVERT(NVARCHAR(MAX), i.UpdatedUtc, 127))
    ) x(FieldName, OldValue, NewValue)
    WHERE ISNULL(x.OldValue, N'') <> ISNULL(x.NewValue, N'');
END;
GO

CREATE TRIGGER dbo.TR_Projects_Audit
ON dbo.Projects
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @Events TABLE (AuditEventId BIGINT NOT NULL, EntityId INT NOT NULL, ActionType NVARCHAR(16) NOT NULL);

    INSERT INTO dbo.AuditEvents (EntityType, EntityId, ActionType, ActorUserId, [Description], CreatedUtc)
    OUTPUT INSERTED.Id, INSERTED.EntityId, INSERTED.ActionType INTO @Events(AuditEventId, EntityId, ActionType)
    SELECT
        N'Project',
        src.EntityId,
        src.ActionType,
        NULL,
        src.[Description],
        SYSUTCDATETIME()
    FROM
    (
        SELECT i.Id AS EntityId, N'Create' AS ActionType, N'Project created.' AS [Description]
        FROM inserted i
        LEFT JOIN deleted d ON d.Id = i.Id
        WHERE d.Id IS NULL
        UNION ALL
        SELECT d.Id AS EntityId, N'Delete' AS ActionType, N'Project deleted.' AS [Description]
        FROM deleted d
        LEFT JOIN inserted i ON i.Id = d.Id
        WHERE i.Id IS NULL
        UNION ALL
        SELECT i.Id AS EntityId, N'Update' AS ActionType, N'Project updated.' AS [Description]
        FROM inserted i
        INNER JOIN deleted d ON d.Id = i.Id
    ) src;

    INSERT INTO dbo.AuditEvents (EntityType, EntityId, ActionType, ActorUserId, [Description], CreatedUtc, FieldName, OldValue, NewValue)
    SELECT
        N'Project',
        e.EntityId,
        e.ActionType,
        NULL,
        N'Project fields changed.',
        SYSUTCDATETIME(),
        x.FieldName,
        x.OldValue,
        x.NewValue
    FROM inserted i
    INNER JOIN deleted d ON d.Id = i.Id
    INNER JOIN @Events e ON e.EntityId = i.Id AND e.ActionType = N'Update'
    CROSS APPLY
    (
        VALUES
            (N'Key', CONVERT(NVARCHAR(MAX), d.[Key]), CONVERT(NVARCHAR(MAX), i.[Key])),
            (N'Name', CONVERT(NVARCHAR(MAX), d.[Name]), CONVERT(NVARCHAR(MAX), i.[Name])),
            (N'Description', CONVERT(NVARCHAR(MAX), d.[Description]), CONVERT(NVARCHAR(MAX), i.[Description])),
            (N'LeadUserId', CONVERT(NVARCHAR(MAX), d.LeadUserId), CONVERT(NVARCHAR(MAX), i.LeadUserId)),
            (N'IsActive', CONVERT(NVARCHAR(MAX), d.IsActive), CONVERT(NVARCHAR(MAX), i.IsActive)),
            (N'CreatedBy', CONVERT(NVARCHAR(MAX), d.CreatedBy), CONVERT(NVARCHAR(MAX), i.CreatedBy)),
            (N'UpdatedBy', CONVERT(NVARCHAR(MAX), d.UpdatedBy), CONVERT(NVARCHAR(MAX), i.UpdatedBy)),
            (N'CreatedUtc', CONVERT(NVARCHAR(MAX), d.CreatedUtc, 127), CONVERT(NVARCHAR(MAX), i.CreatedUtc, 127)),
            (N'UpdatedUtc', CONVERT(NVARCHAR(MAX), d.UpdatedUtc, 127), CONVERT(NVARCHAR(MAX), i.UpdatedUtc, 127))
    ) x(FieldName, OldValue, NewValue)
    WHERE ISNULL(x.OldValue, N'') <> ISNULL(x.NewValue, N'');
END;
GO

CREATE TRIGGER dbo.TR_Issues_Audit
ON dbo.Issues
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @Events TABLE (AuditEventId BIGINT NOT NULL, EntityId INT NOT NULL, ActionType NVARCHAR(16) NOT NULL);

    INSERT INTO dbo.AuditEvents (EntityType, EntityId, ActionType, ActorUserId, [Description], CreatedUtc)
    OUTPUT INSERTED.Id, INSERTED.EntityId, INSERTED.ActionType INTO @Events(AuditEventId, EntityId, ActionType)
    SELECT
        N'Issue',
        src.EntityId,
        src.ActionType,
        NULL,
        src.[Description],
        SYSUTCDATETIME()
    FROM
    (
        SELECT i.Id AS EntityId, N'Create' AS ActionType, N'Issue created.' AS [Description]
        FROM inserted i
        LEFT JOIN deleted d ON d.Id = i.Id
        WHERE d.Id IS NULL
        UNION ALL
        SELECT d.Id AS EntityId, N'Delete' AS ActionType, N'Issue deleted.' AS [Description]
        FROM deleted d
        LEFT JOIN inserted i ON i.Id = d.Id
        WHERE i.Id IS NULL
        UNION ALL
        SELECT
            i.Id AS EntityId,
            CASE WHEN ISNULL(d.[Status], N'') <> ISNULL(i.[Status], N'') THEN N'StatusChange' ELSE N'Update' END AS ActionType,
            CASE WHEN ISNULL(d.[Status], N'') <> ISNULL(i.[Status], N'') THEN N'Issue status changed.' ELSE N'Issue updated.' END AS [Description]
        FROM inserted i
        INNER JOIN deleted d ON d.Id = i.Id
    ) src;

    INSERT INTO dbo.AuditEvents (EntityType, EntityId, ActionType, ActorUserId, [Description], CreatedUtc, FieldName, OldValue, NewValue)
    SELECT
        N'Issue',
        e.EntityId,
        e.ActionType,
        NULL,
        N'Issue fields changed.',
        SYSUTCDATETIME(),
        x.FieldName,
        x.OldValue,
        x.NewValue
    FROM inserted i
    INNER JOIN deleted d ON d.Id = i.Id
    INNER JOIN @Events e ON e.EntityId = i.Id AND e.ActionType IN (N'Update', N'StatusChange')
    CROSS APPLY
    (
        VALUES
            (N'ProjectId', CONVERT(NVARCHAR(MAX), d.ProjectId), CONVERT(NVARCHAR(MAX), i.ProjectId)),
            (N'IssueKey', CONVERT(NVARCHAR(MAX), d.IssueKey), CONVERT(NVARCHAR(MAX), i.IssueKey)),
            (N'Title', CONVERT(NVARCHAR(MAX), d.Title), CONVERT(NVARCHAR(MAX), i.Title)),
            (N'Summary', CONVERT(NVARCHAR(MAX), d.Summary), CONVERT(NVARCHAR(MAX), i.Summary)),
            (N'Description', CONVERT(NVARCHAR(MAX), d.[Description]), CONVERT(NVARCHAR(MAX), i.[Description])),
            (N'IssueType', CONVERT(NVARCHAR(MAX), d.IssueType), CONVERT(NVARCHAR(MAX), i.IssueType)),
            (N'Priority', CONVERT(NVARCHAR(MAX), d.Priority), CONVERT(NVARCHAR(MAX), i.Priority)),
            (N'Status', CONVERT(NVARCHAR(MAX), d.[Status]), CONVERT(NVARCHAR(MAX), i.[Status])),
            (N'AssigneeUserId', CONVERT(NVARCHAR(MAX), d.AssigneeUserId), CONVERT(NVARCHAR(MAX), i.AssigneeUserId)),
            (N'ReporterUserId', CONVERT(NVARCHAR(MAX), d.ReporterUserId), CONVERT(NVARCHAR(MAX), i.ReporterUserId)),
            (N'StoryPoints', CONVERT(NVARCHAR(MAX), d.StoryPoints), CONVERT(NVARCHAR(MAX), i.StoryPoints)),
            (N'CreatedBy', CONVERT(NVARCHAR(MAX), d.CreatedBy), CONVERT(NVARCHAR(MAX), i.CreatedBy)),
            (N'UpdatedBy', CONVERT(NVARCHAR(MAX), d.UpdatedBy), CONVERT(NVARCHAR(MAX), i.UpdatedBy)),
            (N'CreatedUtc', CONVERT(NVARCHAR(MAX), d.CreatedUtc, 127), CONVERT(NVARCHAR(MAX), i.CreatedUtc, 127)),
            (N'UpdatedUtc', CONVERT(NVARCHAR(MAX), d.UpdatedUtc, 127), CONVERT(NVARCHAR(MAX), i.UpdatedUtc, 127))
    ) x(FieldName, OldValue, NewValue)
    WHERE ISNULL(x.OldValue, N'') <> ISNULL(x.NewValue, N'');
END;
GO

CREATE TRIGGER dbo.TR_Comments_Audit
ON dbo.Comments
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @Events TABLE (AuditEventId BIGINT NOT NULL, EntityId INT NOT NULL, ActionType NVARCHAR(16) NOT NULL);

    INSERT INTO dbo.AuditEvents (EntityType, EntityId, ActionType, ActorUserId, [Description], CreatedUtc)
    OUTPUT INSERTED.Id, INSERTED.EntityId, INSERTED.ActionType INTO @Events(AuditEventId, EntityId, ActionType)
    SELECT
        N'Comment',
        src.EntityId,
        src.ActionType,
        NULL,
        src.[Description],
        SYSUTCDATETIME()
    FROM
    (
        SELECT i.Id AS EntityId, N'Create' AS ActionType, N'Comment created.' AS [Description]
        FROM inserted i
        LEFT JOIN deleted d ON d.Id = i.Id
        WHERE d.Id IS NULL
        UNION ALL
        SELECT d.Id AS EntityId, N'Delete' AS ActionType, N'Comment deleted.' AS [Description]
        FROM deleted d
        LEFT JOIN inserted i ON i.Id = d.Id
        WHERE i.Id IS NULL
        UNION ALL
        SELECT i.Id AS EntityId, N'Update' AS ActionType, N'Comment updated.' AS [Description]
        FROM inserted i
        INNER JOIN deleted d ON d.Id = i.Id
    ) src;

    INSERT INTO dbo.AuditEvents (EntityType, EntityId, ActionType, ActorUserId, [Description], CreatedUtc, FieldName, OldValue, NewValue)
    SELECT
        N'Comment',
        e.EntityId,
        e.ActionType,
        NULL,
        N'Comment fields changed.',
        SYSUTCDATETIME(),
        x.FieldName,
        x.OldValue,
        x.NewValue
    FROM inserted i
    INNER JOIN deleted d ON d.Id = i.Id
    INNER JOIN @Events e ON e.EntityId = i.Id AND e.ActionType = N'Update'
    CROSS APPLY
    (
        VALUES
            (N'IssueId', CONVERT(NVARCHAR(MAX), d.IssueId), CONVERT(NVARCHAR(MAX), i.IssueId)),
            (N'AuthorUserId', CONVERT(NVARCHAR(MAX), d.AuthorUserId), CONVERT(NVARCHAR(MAX), i.AuthorUserId)),
            (N'Body', CONVERT(NVARCHAR(MAX), d.Body), CONVERT(NVARCHAR(MAX), i.Body)),
            (N'CreatedBy', CONVERT(NVARCHAR(MAX), d.CreatedBy), CONVERT(NVARCHAR(MAX), i.CreatedBy)),
            (N'UpdatedBy', CONVERT(NVARCHAR(MAX), d.UpdatedBy), CONVERT(NVARCHAR(MAX), i.UpdatedBy)),
            (N'CreatedUtc', CONVERT(NVARCHAR(MAX), d.CreatedUtc, 127), CONVERT(NVARCHAR(MAX), i.CreatedUtc, 127)),
            (N'UpdatedUtc', CONVERT(NVARCHAR(MAX), d.UpdatedUtc, 127), CONVERT(NVARCHAR(MAX), i.UpdatedUtc, 127))
    ) x(FieldName, OldValue, NewValue)
    WHERE ISNULL(x.OldValue, N'') <> ISNULL(x.NewValue, N'');
END;
GO

/* Non-clustered indexes for query patterns */
CREATE INDEX IX_Users_Email ON dbo.Users(Email);
CREATE INDEX IX_Projects_LeadUserId ON dbo.Projects(LeadUserId);
CREATE INDEX IX_Issues_ProjectId_Status_UpdatedUtc ON dbo.Issues(ProjectId, [Status], UpdatedUtc DESC);
CREATE INDEX IX_Issues_AssigneeUserId_UpdatedUtc ON dbo.Issues(AssigneeUserId, UpdatedUtc DESC);
CREATE INDEX IX_Issues_ReporterUserId ON dbo.Issues(ReporterUserId);
CREATE INDEX IX_Comments_IssueId_CreatedUtc ON dbo.Comments(IssueId, CreatedUtc DESC);
CREATE INDEX IX_IssueAttachments_IssueId_CreatedUtc ON dbo.IssueAttachments(IssueId, CreatedUtc DESC);
CREATE INDEX IX_AuditEvents_Entity ON dbo.AuditEvents(EntityType, EntityId, CreatedUtc DESC);
CREATE INDEX IX_AuditEvents_ActorUserId_CreatedUtc ON dbo.AuditEvents(ActorUserId, CreatedUtc DESC);
CREATE INDEX IX_AuditEvents_CorrelationId ON dbo.AuditEvents(CorrelationId) WHERE CorrelationId IS NOT NULL;
GO

/* Optional baseline seed data
   Password hashes below represent a placeholder demo hash and should be replaced for real environments.
*/
INSERT INTO dbo.Roles ([Code], [Name], [Description], IsSystemRole)
VALUES
    (N'Admin', N'Admin', N'User and access management; read-only on projects and work items.', 1),
    (N'ProjectAdmin', N'Manager / Project Admin', N'Manages projects and work items, but not user administration.', 1),
    (N'Contributor', N'Editor / Contributor', N'Can create and update work items.', 1),
    (N'ReadOnly', N'Viewer / ReadOnly', N'Can view data but cannot modify business data.', 1);
GO

INSERT INTO dbo.Permissions ([Code], [Description])
VALUES
    (N'Users.Manage', N'Manage users and onboarding.'),
    (N'Projects.Manage', N'Create and configure projects.'),
    (N'WorkItems.Edit', N'Create and update issues / work items.'),
    (N'Reports.View', N'Access reporting and dashboards.');
GO

INSERT INTO dbo.RolePermissions (RoleCode, PermissionCode)
VALUES
    (N'Admin', N'Users.Manage'), (N'Admin', N'Reports.View'),
    (N'ProjectAdmin', N'Projects.Manage'), (N'ProjectAdmin', N'WorkItems.Edit'), (N'ProjectAdmin', N'Reports.View'),
    (N'Contributor', N'WorkItems.Edit');
GO

INSERT INTO dbo.Users (FirstName, LastName, Email, PasswordHash, [Role], CreatedUtc, UpdatedUtc)
VALUES
    (N'Ava', N'Patel', N'ava.patel@seed.local', N'$2a$11$7C2vAq9Bj8f9i8W7qQv6EeWmXr.2uKxV9umxj8F5L8xw96Woc7f7K', N'Admin', SYSUTCDATETIME(), SYSUTCDATETIME()),
    (N'Noah', N'Kim', N'noah.kim@seed.local', N'$2a$11$7C2vAq9Bj8f9i8W7qQv6EeWmXr.2uKxV9umxj8F5L8xw96Woc7f7K', N'ProjectAdmin', SYSUTCDATETIME(), SYSUTCDATETIME()),
    (N'Maya', N'Chen', N'maya.chen@seed.local', N'$2a$11$7C2vAq9Bj8f9i8W7qQv6EeWmXr.2uKxV9umxj8F5L8xw96Woc7f7K', N'Contributor', SYSUTCDATETIME(), SYSUTCDATETIME()),
    (N'Liam', N'Scott', N'liam.scott@seed.local', N'$2a$11$7C2vAq9Bj8f9i8W7qQv6EeWmXr.2uKxV9umxj8F5L8xw96Woc7f7K', N'Contributor', SYSUTCDATETIME(), SYSUTCDATETIME()),
    (N'Sara', N'Ali', N'sara.ali@seed.local', N'$2a$11$7C2vAq9Bj8f9i8W7qQv6EeWmXr.2uKxV9umxj8F5L8xw96Woc7f7K', N'ReadOnly', SYSUTCDATETIME(), SYSUTCDATETIME()),
    (N'Emma', N'Reed', N'emma.reed@seed.local', N'$2a$11$7C2vAq9Bj8f9i8W7qQv6EeWmXr.2uKxV9umxj8F5L8xw96Woc7f7K', N'Contributor', SYSUTCDATETIME(), SYSUTCDATETIME());
GO

UPDATE u SET u.CreatedBy = u.Id, u.UpdatedBy = u.Id FROM dbo.Users u;
GO

INSERT INTO dbo.Projects ([Key], [Name], [Description], LeadUserId, DeliveryModel, CreatedBy, UpdatedBy, CreatedUtc, UpdatedUtc)
VALUES
    (N'PLAT', N'Platform Reliability', N'Shared services, API infrastructure, and release readiness for the platform team.',
        N'Kanban',
        (SELECT TOP 1 Id FROM dbo.Users WHERE Email = N'ava.patel@seed.local'),
        (SELECT TOP 1 Id FROM dbo.Users WHERE Email = N'ava.patel@seed.local'),
        (SELECT TOP 1 Id FROM dbo.Users WHERE Email = N'ava.patel@seed.local'),
        SYSUTCDATETIME(), SYSUTCDATETIME()),
    (N'GROW', N'Growth Campaign Engine', N'Experiment delivery, onboarding funnel optimization, and campaign tooling for acquisition squads.',
        N'Scrum',
        (SELECT TOP 1 Id FROM dbo.Users WHERE Email = N'noah.kim@seed.local'),
        (SELECT TOP 1 Id FROM dbo.Users WHERE Email = N'noah.kim@seed.local'),
        (SELECT TOP 1 Id FROM dbo.Users WHERE Email = N'noah.kim@seed.local'),
        SYSUTCDATETIME(), SYSUTCDATETIME());
GO

INSERT INTO dbo.Issues (ProjectId, IssueKey, Title, Summary, [Description], IssueType, Priority, [Status], AssigneeUserId, ReporterUserId, StoryPoints, CreatedUtc, UpdatedUtc, CreatedBy, UpdatedBy)
VALUES
    (1, N'PLAT-1', N'Stabilize release deployment pipeline', N'Intermittent failures are blocking release candidates.',
        N'Investigate failing deployment jobs, add retry logic, and improve rollback visibility for release managers.',
        N'Bug', N'High', N'InProgress',
        (SELECT TOP 1 Id FROM dbo.Users WHERE Email = N'maya.chen@seed.local'),
        (SELECT TOP 1 Id FROM dbo.Users WHERE Email = N'ava.patel@seed.local'), 8, SYSUTCDATETIME(), SYSUTCDATETIME(),
        (SELECT TOP 1 Id FROM dbo.Users WHERE Email = N'ava.patel@seed.local'),
        (SELECT TOP 1 Id FROM dbo.Users WHERE Email = N'ava.patel@seed.local')),
    (1, N'PLAT-2', N'Create production incident drill checklist', N'Team needs a reusable runbook for on-call drills.',
        N'Draft a checklist covering alert triage, escalation handoff, and postmortem capture for practice incidents.',
        N'Task', N'Medium', N'Backlog',
        (SELECT TOP 1 Id FROM dbo.Users WHERE Email = N'liam.scott@seed.local'),
        (SELECT TOP 1 Id FROM dbo.Users WHERE Email = N'ava.patel@seed.local'), 3, SYSUTCDATETIME(), SYSUTCDATETIME(),
        (SELECT TOP 1 Id FROM dbo.Users WHERE Email = N'ava.patel@seed.local'),
        (SELECT TOP 1 Id FROM dbo.Users WHERE Email = N'ava.patel@seed.local'));
GO

INSERT INTO dbo.Comments (IssueId, AuthorUserId, Body, CreatedUtc, UpdatedUtc, CreatedBy, UpdatedBy)
VALUES
    (1, (SELECT TOP 1 Id FROM dbo.Users WHERE Email = N'ava.patel@seed.local'),
        N'Release engineering confirmed the failure pattern appears only on parallel deploy steps.',
        SYSUTCDATETIME(), SYSUTCDATETIME(),
        (SELECT TOP 1 Id FROM dbo.Users WHERE Email = N'ava.patel@seed.local'),
        (SELECT TOP 1 Id FROM dbo.Users WHERE Email = N'ava.patel@seed.local'));
GO

