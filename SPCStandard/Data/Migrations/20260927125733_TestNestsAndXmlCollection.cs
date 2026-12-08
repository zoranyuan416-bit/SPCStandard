using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SPCStandard.Data.Migrations
{
    /// <inheritdoc />
    public partial class TestNestsAndXmlCollection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM TemperatureStatuses; UPDATE MachineStatuses SET Status=0,ExpireAt=NULL,PassedAt=NULL,LastTestId=NULL,ReceiptOrder=0;");
            migrationBuilder.DropPrimaryKey(
                name: "PK_TemperatureStatuses",
                table: "TemperatureStatuses");

            migrationBuilder.DropIndex(
                name: "IX_SpcStandardPartTest_SpcTestId_StandardPartId_Temperature",
                table: "SpcStandardPartTest");

            migrationBuilder.AddColumn<int>(
                name: "TestNestId",
                table: "TemperatureStatuses",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "EffectiveAt",
                table: "TemperatureStatuses",
                type: "TEXT",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<int>(
                name: "TestNestId",
                table: "SpcStandardPartTest",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TestNestName",
                table: "SpcStandardPartTest",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddPrimaryKey(
                name: "PK_TemperatureStatuses",
                table: "TemperatureStatuses",
                columns: new[] { "TestNestId", "Temperature" });

            migrationBuilder.CreateTable(
                name: "TestNests",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    MachineId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TestNests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TestNests_Machines_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machines",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "XmlCollectionRecords",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ContentHash = table.Column<string>(type: "TEXT", nullable: false),
                    FileName = table.Column<string>(type: "TEXT", nullable: false),
                    SourcePath = table.Column<string>(type: "TEXT", nullable: false),
                    ArchivePath = table.Column<string>(type: "TEXT", nullable: true),
                    Succeeded = table.Column<bool>(type: "INTEGER", nullable: false),
                    Error = table.Column<string>(type: "TEXT", nullable: true),
                    SpcTestId = table.Column<long>(type: "INTEGER", nullable: true),
                    ProcessedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_XmlCollectionRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_XmlCollectionRecords_Tests_SpcTestId",
                        column: x => x.SpcTestId,
                        principalTable: "Tests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "XmlCollectionSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DirectoryPath = table.Column<string>(type: "TEXT", nullable: false),
                    IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    LastError = table.Column<string>(type: "TEXT", nullable: true),
                    LastScanAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_XmlCollectionSettings", x => x.Id);
                    table.CheckConstraint("CK_XmlCollectionSettings", "Id = 1");
                });

            migrationBuilder.CreateTable(
                name: "TestNestTemperatures",
                columns: table => new
                {
                    TestNestId = table.Column<int>(type: "INTEGER", nullable: false),
                    Temperature = table.Column<decimal>(type: "TEXT", nullable: false),
                    IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TestNestTemperatures", x => new { x.TestNestId, x.Temperature });
                    table.ForeignKey(
                        name: "FK_TestNestTemperatures_TestNests_TestNestId",
                        column: x => x.TestNestId,
                        principalTable: "TestNests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.Sql("""
                INSERT INTO TestNests(MachineId,Name,IsEnabled)
                SELECT m.Id,n.Name,1 FROM Machines m CROSS JOIN
                    (SELECT 'LeftA' Name UNION ALL SELECT 'LeftB' UNION ALL SELECT 'RightA' UNION ALL SELECT 'RightB') n;
                INSERT INTO TestNestTemperatures(TestNestId,Temperature,IsEnabled)
                SELECT n.Id,t.Temperature,t.IsEnabled FROM TestNests n JOIN MachineTemperatures t ON t.MachineId=n.MachineId;
                UPDATE MachineStatuses SET Status=4 WHERE NOT EXISTS
                    (SELECT 1 FROM TestNests n JOIN TestNestTemperatures t ON t.TestNestId=n.Id
                     WHERE n.MachineId=MachineStatuses.MachineId AND n.IsEnabled=1 AND t.IsEnabled=1);
                """);

            migrationBuilder.CreateIndex(
                name: "IX_TemperatureStatuses_MachineId",
                table: "TemperatureStatuses",
                column: "MachineId");

            migrationBuilder.CreateIndex(
                name: "IX_SpcStandardPartTest_SpcTestId_StandardPartId_TestNestId_Temperature",
                table: "SpcStandardPartTest",
                columns: new[] { "SpcTestId", "StandardPartId", "TestNestId", "Temperature" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SpcStandardPartTest_TestNestId",
                table: "SpcStandardPartTest",
                column: "TestNestId");

            migrationBuilder.CreateIndex(
                name: "IX_TestNests_MachineId_Name",
                table: "TestNests",
                columns: new[] { "MachineId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_XmlCollectionRecords_ContentHash",
                table: "XmlCollectionRecords",
                column: "ContentHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_XmlCollectionRecords_SpcTestId",
                table: "XmlCollectionRecords",
                column: "SpcTestId");

            migrationBuilder.AddForeignKey(
                name: "FK_SpcStandardPartTest_TestNests_TestNestId",
                table: "SpcStandardPartTest",
                column: "TestNestId",
                principalTable: "TestNests",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TemperatureStatuses_TestNests_TestNestId",
                table: "TemperatureStatuses",
                column: "TestNestId",
                principalTable: "TestNests",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SpcStandardPartTest_TestNests_TestNestId",
                table: "SpcStandardPartTest");

            migrationBuilder.DropForeignKey(
                name: "FK_TemperatureStatuses_TestNests_TestNestId",
                table: "TemperatureStatuses");

            migrationBuilder.DropTable(
                name: "TestNestTemperatures");

            migrationBuilder.DropTable(
                name: "XmlCollectionRecords");

            migrationBuilder.DropTable(
                name: "XmlCollectionSettings");

            migrationBuilder.DropTable(
                name: "TestNests");

            migrationBuilder.DropPrimaryKey(
                name: "PK_TemperatureStatuses",
                table: "TemperatureStatuses");

            migrationBuilder.DropIndex(
                name: "IX_TemperatureStatuses_MachineId",
                table: "TemperatureStatuses");

            migrationBuilder.DropIndex(
                name: "IX_SpcStandardPartTest_SpcTestId_StandardPartId_TestNestId_Temperature",
                table: "SpcStandardPartTest");

            migrationBuilder.DropIndex(
                name: "IX_SpcStandardPartTest_TestNestId",
                table: "SpcStandardPartTest");

            migrationBuilder.DropColumn(
                name: "TestNestId",
                table: "TemperatureStatuses");

            migrationBuilder.DropColumn(
                name: "EffectiveAt",
                table: "TemperatureStatuses");

            migrationBuilder.DropColumn(
                name: "TestNestId",
                table: "SpcStandardPartTest");

            migrationBuilder.DropColumn(
                name: "TestNestName",
                table: "SpcStandardPartTest");

            migrationBuilder.AddPrimaryKey(
                name: "PK_TemperatureStatuses",
                table: "TemperatureStatuses",
                columns: new[] { "MachineId", "Temperature" });

            migrationBuilder.CreateIndex(
                name: "IX_SpcStandardPartTest_SpcTestId_StandardPartId_Temperature",
                table: "SpcStandardPartTest",
                columns: new[] { "SpcTestId", "StandardPartId", "Temperature" },
                unique: true);
        }
    }
}
