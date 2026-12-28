using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BSkyClone.Migrations
{
    /// <inheritdoc />
    public partial class AddUserPronouns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF COL_LENGTH('UserSettings', 'EnablePostViewCounts') IS NULL
BEGIN
    ALTER TABLE [UserSettings] ADD [EnablePostViewCounts] bit NULL DEFAULT 1;
END

IF COL_LENGTH('UserSettings', 'NotificationPreferencesJson') IS NULL
BEGIN
    ALTER TABLE [UserSettings] ADD [NotificationPreferencesJson] nvarchar(max) NULL;
END

IF COL_LENGTH('Users', 'Pronouns') IS NULL
BEGIN
    ALTER TABLE [Users] ADD [Pronouns] nvarchar(200) NULL;
END

IF COL_LENGTH('Posts', 'ViewCount') IS NULL
BEGIN
    ALTER TABLE [Posts] ADD [ViewCount] int NOT NULL DEFAULT 0;
END
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EnablePostViewCounts",
                table: "UserSettings");

            migrationBuilder.DropColumn(
                name: "NotificationPreferencesJson",
                table: "UserSettings");

            migrationBuilder.DropColumn(
                name: "Pronouns",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "ViewCount",
                table: "Posts");
        }
    }
}
