using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BSkyClone.Migrations
{
    /// <inheritdoc />
    public partial class AddPostDrafts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF OBJECT_ID(N'[PostDrafts]', N'U') IS NULL
BEGIN
    CREATE TABLE [PostDrafts] (
        [Id] uniqueidentifier NOT NULL DEFAULT (newsequentialid()),
        [UserId] uniqueidentifier NOT NULL,
        [DraftId] nvarchar(64) NOT NULL,
        [PayloadJson] nvarchar(max) NOT NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT (getutcdate()),
        [UpdatedAt] datetime2 NOT NULL DEFAULT (getutcdate()),
        CONSTRAINT [PK_PostDrafts] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_PostDraftUser] FOREIGN KEY ([UserId]) REFERENCES [Users] ([Id]) ON DELETE CASCADE
    );
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_PostDrafts_UserId_DraftId' AND object_id = OBJECT_ID(N'[PostDrafts]'))
BEGIN
    CREATE UNIQUE INDEX [IX_PostDrafts_UserId_DraftId] ON [PostDrafts] ([UserId], [DraftId]);
END
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PostDrafts");
        }
    }
}
