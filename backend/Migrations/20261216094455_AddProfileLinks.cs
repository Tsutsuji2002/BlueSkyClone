using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BSkyClone.Migrations
{
    /// <inheritdoc />
    public partial class AddProfileLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF OBJECT_ID(N'[HiddenRepostAccounts]', N'U') IS NULL
BEGIN
    CREATE TABLE [HiddenRepostAccounts] (
        [UserId] uniqueidentifier NOT NULL,
        [TargetUserId] uniqueidentifier NOT NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT (getutcdate()),
        CONSTRAINT [PK_HiddenRepostAccounts] PRIMARY KEY ([UserId], [TargetUserId]),
        CONSTRAINT [FK_HiddenRepostOwner] FOREIGN KEY ([UserId]) REFERENCES [Users] ([Id]),
        CONSTRAINT [FK_HiddenRepostTargetUser] FOREIGN KEY ([TargetUserId]) REFERENCES [Users] ([Id])
    );
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HiddenRepostAccounts_TargetUserId' AND object_id = OBJECT_ID(N'[HiddenRepostAccounts]'))
BEGIN
    CREATE INDEX [IX_HiddenRepostAccounts_TargetUserId] ON [HiddenRepostAccounts] ([TargetUserId]);
END

IF OBJECT_ID(N'[ProfileLinks]', N'U') IS NULL
BEGIN
    CREATE TABLE [ProfileLinks] (
        [Id] uniqueidentifier NOT NULL DEFAULT (newsequentialid()),
        [UserId] uniqueidentifier NOT NULL,
        [Url] nvarchar(2048) NOT NULL,
        [Title] nvarchar(64) NULL,
        [IconUrl] nvarchar(2048) NULL,
        [SortOrder] int NOT NULL,
        [RecordUri] nvarchar(512) NULL,
        [RecordCid] nvarchar(128) NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT (getutcdate()),
        CONSTRAINT [PK_ProfileLinks] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_ProfileLinkUser] FOREIGN KEY ([UserId]) REFERENCES [Users] ([Id]) ON DELETE CASCADE
    );
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ProfileLinks_UserId_SortOrder' AND object_id = OBJECT_ID(N'[ProfileLinks]'))
BEGIN
    CREATE INDEX [IX_ProfileLinks_UserId_SortOrder] ON [ProfileLinks] ([UserId], [SortOrder]);
END
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "HiddenRepostAccounts");

            migrationBuilder.DropTable(
                name: "ProfileLinks");
        }
    }
}
