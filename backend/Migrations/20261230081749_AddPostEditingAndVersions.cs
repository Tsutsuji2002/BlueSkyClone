using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BSkyClone.Migrations
{
    /// <inheritdoc />
    public partial class AddPostEditingAndVersions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF COL_LENGTH('Posts', 'EditedAt') IS NULL
BEGIN
    ALTER TABLE [Posts] ADD [EditedAt] datetime2 NULL;
END

IF OBJECT_ID('PostVersions', 'U') IS NULL
BEGIN
    CREATE TABLE [PostVersions] (
        [Id] uniqueidentifier NOT NULL DEFAULT (newsequentialid()),
        [PostId] uniqueidentifier NOT NULL,
        [VersionNumber] int NOT NULL,
        [Content] nvarchar(max) NULL,
        [FacetsJson] nvarchar(max) NULL,
        [AltTextsJson] nvarchar(max) NULL,
        [Cid] nvarchar(200) NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT (getutcdate()),
        CONSTRAINT [PK_PostVersions] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_PostVersion_Post] FOREIGN KEY ([PostId]) REFERENCES [Posts] ([Id]) ON DELETE CASCADE
    );
    CREATE UNIQUE INDEX [IX_PostVersions_PostId_VersionNumber] ON [PostVersions] ([PostId], [VersionNumber]);
END
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PostVersions");

            migrationBuilder.DropColumn(
                name: "EditedAt",
                table: "Posts");
        }
    }
}
