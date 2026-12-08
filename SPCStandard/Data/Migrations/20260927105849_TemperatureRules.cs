using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SPCStandard.Data.Migrations
{
    /// <inheritdoc />
    public partial class TemperatureRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SpcStandardPartTest_SpcTestId_StandardPartId",
                table: "SpcStandardPartTest");

            migrationBuilder.DropIndex(
                name: "IX_RuleItems_StandardPartId_TestItemId",
                table: "RuleItems");

            migrationBuilder.AddColumn<decimal>(
                name: "Temperature",
                table: "SpcStandardPartTest",
                type: "TEXT",
                nullable: false,
                defaultValue: 25m);

            migrationBuilder.AddColumn<decimal>(
                name: "Temperature",
                table: "RuleItems",
                type: "TEXT",
                nullable: false,
                defaultValue: 25m);

            migrationBuilder.AddColumn<string>(
                name: "RequiredTemperatures",
                table: "Machines",
                type: "TEXT",
                nullable: false,
                defaultValue: "25");

            migrationBuilder.CreateTable(
                name: "TemperatureStatuses",
                columns: table => new
                {
                    MachineId = table.Column<int>(type: "INTEGER", nullable: false),
                    Temperature = table.Column<decimal>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    LastTestId = table.Column<long>(type: "INTEGER", nullable: true),
                    ReceiptOrder = table.Column<long>(type: "INTEGER", nullable: false),
                    ReceivedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CandidateExpireAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ValidityMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    QualifiedOrder = table.Column<long>(type: "INTEGER", nullable: false),
                    QualifiedExpireAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TemperatureStatuses", x => new { x.MachineId, x.Temperature });
                    table.ForeignKey(
                        name: "FK_TemperatureStatuses_Machines_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machines",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TemperatureStatuses_Tests_LastTestId",
                        column: x => x.LastTestId,
                        principalTable: "Tests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SpcStandardPartTest_SpcTestId_StandardPartId_Temperature",
                table: "SpcStandardPartTest",
                columns: new[] { "SpcTestId", "StandardPartId", "Temperature" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RuleItems_StandardPartId_Temperature_TestItemId",
                table: "RuleItems",
                columns: new[] { "StandardPartId", "Temperature", "TestItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TemperatureStatuses_LastTestId",
                table: "TemperatureStatuses",
                column: "LastTestId");
            migrationBuilder.Sql("""
                INSERT INTO TemperatureStatuses
                    (MachineId, Temperature, Status, LastTestId, ReceiptOrder, ReceivedAt, CandidateExpireAt, ValidityMinutes, QualifiedOrder, QualifiedExpireAt)
                SELECT s.MachineId, '25.0', t.Result, s.LastTestId, s.ReceiptOrder, t.ReceivedAt, t.ExpireAt, t.ValidityMinutes,
                    CASE WHEN t.Result = 1 THEN s.ReceiptOrder ELSE 0 END, s.ExpireAt
                FROM MachineStatuses s JOIN Tests t ON t.Id = s.LastTestId;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TemperatureStatuses");

            migrationBuilder.DropIndex(
                name: "IX_SpcStandardPartTest_SpcTestId_StandardPartId_Temperature",
                table: "SpcStandardPartTest");

            migrationBuilder.DropIndex(
                name: "IX_RuleItems_StandardPartId_Temperature_TestItemId",
                table: "RuleItems");

            migrationBuilder.DropColumn(
                name: "Temperature",
                table: "SpcStandardPartTest");

            migrationBuilder.DropColumn(
                name: "Temperature",
                table: "RuleItems");

            migrationBuilder.DropColumn(
                name: "RequiredTemperatures",
                table: "Machines");

            migrationBuilder.CreateIndex(
                name: "IX_SpcStandardPartTest_SpcTestId_StandardPartId",
                table: "SpcStandardPartTest",
                columns: new[] { "SpcTestId", "StandardPartId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RuleItems_StandardPartId_TestItemId",
                table: "RuleItems",
                columns: new[] { "StandardPartId", "TestItemId" },
                unique: true);
        }
    }
}
