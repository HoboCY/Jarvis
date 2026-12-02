using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jarvis.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddEmailMonitoring : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EmailMonitorSeenMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Provider = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    ExternalMessageId = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    ImportanceLevel = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Notified = table.Column<bool>(type: "INTEGER", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    FirstSeenAtMs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailMonitorSeenMessages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EmailMonitorSeenMessages_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "EmailMonitorSettings",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    IntervalMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    MaxEmailsPerCheck = table.Column<int>(type: "INTEGER", nullable: false),
                    UseAiClassification = table.Column<bool>(type: "INTEGER", nullable: false),
                    VipSendersJson = table.Column<string>(type: "TEXT", maxLength: 20000, nullable: false),
                    ImportantKeywordsJson = table.Column<string>(type: "TEXT", maxLength: 20000, nullable: false),
                    LastCheckedAtMs = table.Column<long>(type: "INTEGER", nullable: true),
                    LastSummary = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    UpdatedAtMs = table.Column<long>(type: "INTEGER", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 0L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailMonitorSettings", x => x.UserId);
                    table.ForeignKey(
                        name: "FK_EmailMonitorSettings_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EmailMonitorSeenMessages_UserId_FirstSeenAtMs",
                table: "EmailMonitorSeenMessages",
                columns: new[] { "UserId", "FirstSeenAtMs" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailMonitorSeenMessages_UserId_Provider_ExternalMessageId",
                table: "EmailMonitorSeenMessages",
                columns: new[] { "UserId", "Provider", "ExternalMessageId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EmailMonitorSeenMessages");

            migrationBuilder.DropTable(
                name: "EmailMonitorSettings");
        }
    }
}
