using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SPCStandard.Data.Migrations
{
    /// <inheritdoc />
    public partial class ProductDayChartSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SiteTimeZoneId",
                table: "Tests",
                type: "TEXT",
                nullable: false,
                defaultValue: "UTC");

            migrationBuilder.AddColumn<string>(
                name: "SerialNumberSnapshot",
                table: "SpcStandardPartTest",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SerialNumberStatus",
                table: "SpcStandardPartTest",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "TimeZoneId",
                table: "Sites",
                type: "TEXT",
                maxLength: 100,
                nullable: false,
                defaultValue: "UTC");

            migrationBuilder.CreateIndex(
                name: "IX_Tests_MachineId_TestedAt_ReceivedAt",
                table: "Tests",
                columns: new[] { "MachineId", "TestedAt", "ReceivedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SpcStandardPartTest_SerialNumberSnapshot_Temperature_TestNestId",
                table: "SpcStandardPartTest",
                columns: new[] { "SerialNumberSnapshot", "Temperature", "TestNestId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Tests_MachineId_TestedAt_ReceivedAt",
                table: "Tests");

            migrationBuilder.DropIndex(
                name: "IX_SpcStandardPartTest_SerialNumberSnapshot_Temperature_TestNestId",
                table: "SpcStandardPartTest");

            migrationBuilder.DropColumn(
                name: "SiteTimeZoneId",
                table: "Tests");

            migrationBuilder.DropColumn(
                name: "SerialNumberSnapshot",
                table: "SpcStandardPartTest");

            migrationBuilder.DropColumn(
                name: "SerialNumberStatus",
                table: "SpcStandardPartTest");

            migrationBuilder.DropColumn(
                name: "TimeZoneId",
                table: "Sites");
        }
    }
}
