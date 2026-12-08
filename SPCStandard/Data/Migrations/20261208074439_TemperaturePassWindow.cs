using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SPCStandard.Data.Migrations
{
    /// <inheritdoc />
    public partial class TemperaturePassWindow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LastPassAt",
                table: "TemperatureStatuses",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "LastPassOrder",
                table: "TemperatureStatuses",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "PassWindowMinutes",
                table: "Settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 10);

            // Recover each combination's last successful test, including when its last test was a failure.
            migrationBuilder.Sql("""
                WITH PassTests AS (
                    SELECT t.Id, t.MachineId, p.TestNestId, p.Temperature, t.ReceiptOrder, t.ValidityMinutes,
                        CASE WHEN t.Source = 'XML' THEN t.TestedAt ELSE t.ReceivedAt END AS PassAt
                    FROM Tests t JOIN SpcStandardPartTest p ON p.SpcTestId = t.Id
                    WHERE p.Result = 1 AND p.TestNestId IS NOT NULL
                ), Ranked AS (
                    SELECT *, ROW_NUMBER() OVER (
                        PARTITION BY MachineId, TestNestId, Temperature ORDER BY PassAt DESC, ReceiptOrder DESC
                    ) AS Position
                    FROM PassTests
                )
                UPDATE TemperatureStatuses AS s
                SET LastPassAt = p.PassAt, LastPassOrder = p.ReceiptOrder, ValidityMinutes = p.ValidityMinutes,
                    CandidateExpireAt = CASE WHEN s.Status = 1 THEN s.CandidateExpireAt
                        ELSE strftime('%Y-%m-%d %H:%M:%f', p.PassAt, '+' || p.ValidityMinutes || ' minutes') END
                FROM Ranked p
                WHERE p.Position = 1 AND p.MachineId = s.MachineId AND p.TestNestId = s.TestNestId AND p.Temperature = s.Temperature;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE TemperatureStatuses
                SET CandidateExpireAt = NULL,
                    ValidityMinutes = COALESCE((SELECT t.ValidityMinutes FROM Tests t WHERE t.Id = LastTestId), ValidityMinutes)
                WHERE Status = 2;
                """);
            migrationBuilder.DropColumn(
                name: "LastPassAt",
                table: "TemperatureStatuses");

            migrationBuilder.DropColumn(
                name: "LastPassOrder",
                table: "TemperatureStatuses");

            migrationBuilder.DropColumn(
                name: "PassWindowMinutes",
                table: "Settings");
        }
    }
}
