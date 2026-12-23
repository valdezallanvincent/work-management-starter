using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Starter.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Notifications became a module with tables of their own. Moves the existing rows there, and adds what
    /// the messages to the assistant module need.
    /// </summary>
    public partial class SplitModules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The module's own migration runs first, so its tables exist when both share this database. When
            // notifications run as a separate service, they are in a database this script cannot reach. It then
            // stops, because going on would delete every notification.
            migrationBuilder.Sql("""
                IF OBJECT_ID(N'[notifications].[Notifications]') IS NOT NULL
                BEGIN
                    INSERT INTO [notifications].[Notifications] ([Id], [RecipientId], [Message], [WorkItemId], [CreatedAtUtc], [ReadAtUtc])
                    SELECT [Id], [RecipientId], [Message], [WorkItemId], [CreatedAtUtc], [ReadAtUtc] FROM [Notifications];

                    INSERT INTO [notifications].[ProcessedMessages] ([MessageId], [ProcessedAtUtc])
                    SELECT [MessageId], MIN([ProcessedAtUtc]) FROM [ProcessedMessages] GROUP BY [MessageId];
                END
                ELSE IF EXISTS (SELECT 1 FROM [Notifications])
                BEGIN
                    THROW 50000, N'This database still holds notifications. Start the API once with Modules:Notifications set to true, or copy them to the database of the notifications service and empty the table.', 1;
                END
                """);

            migrationBuilder.DropTable(
                name: "Notifications");

            migrationBuilder.DropTable(
                name: "ProcessedMessages");

            // SQL Server fills these for existing rows and does not allow a default value on them.
            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "WorkItemComments",
                type: "rowversion",
                nullable: false);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "Users",
                type: "rowversion",
                nullable: false);

            migrationBuilder.CreateTable(
                name: "ContentSyncs",
                columns: table => new
                {
                    Number = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    StartedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContentSyncs", x => x.Number);
                });
        }

        /// <remarks>Recreates the old tables empty. The notifications stay in the module's tables.</remarks>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ContentSyncs");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "WorkItemComments");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "Users");

            migrationBuilder.CreateTable(
                name: "Notifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Message = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ReadAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RecipientId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Notifications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Notifications_Users_RecipientId",
                        column: x => x.RecipientId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProcessedMessages",
                columns: table => new
                {
                    MessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Consumer = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    ProcessedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessedMessages", x => new { x.MessageId, x.Consumer });
                });

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_RecipientId_CreatedAtUtc",
                table: "Notifications",
                columns: new[] { "RecipientId", "CreatedAtUtc" });
        }
    }
}
