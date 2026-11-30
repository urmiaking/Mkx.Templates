using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mkx.Templates.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261130204356_AddAuditTrail : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AuditLogs",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OccurredUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                ActorId = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                ActorName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                Source = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                CorrelationId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                IpAddress = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                EntityName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                EntityId = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: true),
                Action = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                ChangesJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ChangeCount = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AuditLogs", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AuditLogs_Action_OccurredUtc",
            table: "AuditLogs",
            columns: new[] { "Action", "OccurredUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_AuditLogs_ActorId_OccurredUtc",
            table: "AuditLogs",
            columns: new[] { "ActorId", "OccurredUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_AuditLogs_EntityName_OccurredUtc",
            table: "AuditLogs",
            columns: new[] { "EntityName", "OccurredUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_AuditLogs_OccurredUtc_Id",
            table: "AuditLogs",
            columns: new[] { "OccurredUtc", "Id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AuditLogs");
    }
}
