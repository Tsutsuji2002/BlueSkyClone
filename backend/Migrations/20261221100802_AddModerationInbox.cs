using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BSkyClone.Migrations
{
    /// <inheritdoc />
    public partial class AddModerationInbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF COL_LENGTH('Reports', 'ResolutionNote') IS NULL
BEGIN
    ALTER TABLE [Reports] ADD [ResolutionNote] nvarchar(1000) NULL;
END
IF COL_LENGTH('Reports', 'ReviewedAt') IS NULL
BEGIN
    ALTER TABLE [Reports] ADD [ReviewedAt] datetime2 NULL;
END
IF COL_LENGTH('Reports', 'ReviewedByAdminId') IS NULL
BEGIN
    ALTER TABLE [Reports] ADD [ReviewedByAdminId] uniqueidentifier NULL;
END

IF OBJECT_ID(N'[ModerationNotices]', N'U') IS NULL
BEGIN
    CREATE TABLE [ModerationNotices] (
        [Id] uniqueidentifier NOT NULL DEFAULT (newsequentialid()),
        [UserId] uniqueidentifier NOT NULL,
        [ActionType] nvarchar(32) NOT NULL DEFAULT N'info',
        [Title] nvarchar(200) NOT NULL,
        [Message] nvarchar(max) NOT NULL,
        [SubjectType] nvarchar(32) NULL,
        [SubjectUri] nvarchar(512) NULL,
        [LabelVal] nvarchar(100) NULL,
        [StrikePoints] int NOT NULL DEFAULT 0,
        [ExpiresAt] datetime2 NULL,
        [IsResolved] bit NOT NULL DEFAULT 0,
        [IsRead] bit NOT NULL DEFAULT 0,
        [CreatedByAdminId] uniqueidentifier NULL,
        [RelatedReportId] uniqueidentifier NULL,
        [ExternalId] nvarchar(256) NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT (getutcdate()),
        CONSTRAINT [PK_ModerationNotices] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_ModerationNoticeUser] FOREIGN KEY ([UserId]) REFERENCES [Users] ([Id]) ON DELETE CASCADE
    );
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ModerationNotices_UserId_CreatedAt' AND object_id = OBJECT_ID(N'[ModerationNotices]'))
BEGIN
    CREATE INDEX [IX_ModerationNotices_UserId_CreatedAt] ON [ModerationNotices] ([UserId], [CreatedAt]);
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ModerationNotices_UserId_ExternalId' AND object_id = OBJECT_ID(N'[ModerationNotices]'))
BEGIN
    CREATE INDEX [IX_ModerationNotices_UserId_ExternalId] ON [ModerationNotices] ([UserId], [ExternalId]);
END

IF OBJECT_ID(N'[ModerationAppeals]', N'U') IS NULL
BEGIN
    CREATE TABLE [ModerationAppeals] (
        [Id] uniqueidentifier NOT NULL DEFAULT (newsequentialid()),
        [NoticeId] uniqueidentifier NOT NULL,
        [UserId] uniqueidentifier NOT NULL,
        [Reason] nvarchar(1000) NOT NULL,
        [Status] nvarchar(20) NOT NULL DEFAULT N'pending',
        [ResolutionNote] nvarchar(1000) NULL,
        [ReviewedByAdminId] uniqueidentifier NULL,
        [ReviewedAt] datetime2 NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT (getutcdate()),
        CONSTRAINT [PK_ModerationAppeals] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_ModerationAppealNotice] FOREIGN KEY ([NoticeId]) REFERENCES [ModerationNotices] ([Id]) ON DELETE CASCADE,
        CONSTRAINT [FK_ModerationAppealUser] FOREIGN KEY ([UserId]) REFERENCES [Users] ([Id])
    );
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ModerationAppeals_NoticeId' AND object_id = OBJECT_ID(N'[ModerationAppeals]'))
BEGIN
    CREATE INDEX [IX_ModerationAppeals_NoticeId] ON [ModerationAppeals] ([NoticeId]);
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ModerationAppeals_Status_CreatedAt' AND object_id = OBJECT_ID(N'[ModerationAppeals]'))
BEGIN
    CREATE INDEX [IX_ModerationAppeals_Status_CreatedAt] ON [ModerationAppeals] ([Status], [CreatedAt]);
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ModerationAppeals_UserId' AND object_id = OBJECT_ID(N'[ModerationAppeals]'))
BEGIN
    CREATE INDEX [IX_ModerationAppeals_UserId] ON [ModerationAppeals] ([UserId]);
END
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ModerationAppeals");

            migrationBuilder.DropTable(
                name: "ModerationNotices");

            migrationBuilder.DropColumn(
                name: "ResolutionNote",
                table: "Reports");

            migrationBuilder.DropColumn(
                name: "ReviewedAt",
                table: "Reports");

            migrationBuilder.DropColumn(
                name: "ReviewedByAdminId",
                table: "Reports");
        }
    }
}
