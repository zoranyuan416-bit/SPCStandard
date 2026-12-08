using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SPCStandard.Data.Migrations
{
    /// <inheritdoc />
    public partial class MachineNumericTemperatures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TABLE NumericTemperatureMap(Name TEXT PRIMARY KEY, Temperature TEXT NOT NULL);
                INSERT INTO NumericTemperatureMap
                SELECT Name, CASE WHEN instr(Name,'.')=0 THEN Name || '.0' ELSE Name END
                FROM TestConditions
                WHERE json_valid(Name) AND CASE WHEN json_valid(Name) THEN json_type(Name) IN ('integer','real') AND CAST(Name AS REAL) BETWEEN -273.15 AND 10000 ELSE 0 END;
                CREATE TABLE MachineTemperatures (
                    MachineId INTEGER NOT NULL, Temperature TEXT NOT NULL, IsEnabled INTEGER NOT NULL,
                    PRIMARY KEY(MachineId,Temperature), FOREIGN KEY(MachineId) REFERENCES Machines(Id) ON DELETE RESTRICT);
                INSERT INTO MachineTemperatures SELECT m.MachineId,n.Temperature,m.IsEnabled
                    FROM MachineConditions m JOIN NumericTemperatureMap n ON n.Name=m.ConditionName;
                CREATE TABLE RemovedTemperatureTests(Id INTEGER PRIMARY KEY);
                INSERT INTO RemovedTemperatureTests SELECT DISTINCT SpcTestId FROM SpcStandardPartTest WHERE ConditionName NOT IN (SELECT Name FROM NumericTemperatureMap);
                UPDATE MachineStatuses SET LastTestId=NULL,Status=0,ExpireAt=NULL,PassedAt=NULL WHERE LastTestId IN (SELECT Id FROM RemovedTemperatureTests);
                DELETE FROM TemperatureStatuses WHERE ConditionName NOT IN (SELECT Name FROM NumericTemperatureMap) OR LastTestId IN (SELECT Id FROM RemovedTemperatureTests);
                DELETE FROM SpcTestResult WHERE PartTestId IN (SELECT Id FROM SpcStandardPartTest WHERE SpcTestId IN (SELECT Id FROM RemovedTemperatureTests));
                DELETE FROM Artifacts WHERE SpcTestId IN (SELECT Id FROM RemovedTemperatureTests);
                DELETE FROM SpcStandardPartTest WHERE SpcTestId IN (SELECT Id FROM RemovedTemperatureTests);
                DELETE FROM Tests WHERE Id IN (SELECT Id FROM RemovedTemperatureTests);
                DELETE FROM RuleItems WHERE ConditionName NOT IN (SELECT Name FROM NumericTemperatureMap);
                UPDATE RuleItems SET Temperature=(SELECT Temperature FROM NumericTemperatureMap WHERE Name=ConditionName);
                UPDATE SpcStandardPartTest SET Temperature=(SELECT Temperature FROM NumericTemperatureMap WHERE Name=ConditionName);
                CREATE TABLE NumericTemperatureStatuses (
                    MachineId INTEGER NOT NULL, Temperature TEXT NOT NULL, Status INTEGER NOT NULL, LastTestId INTEGER NULL,
                    ReceiptOrder INTEGER NOT NULL, ReceivedAt TEXT NOT NULL, CandidateExpireAt TEXT NULL, ValidityMinutes INTEGER NOT NULL,
                    QualifiedOrder INTEGER NOT NULL, QualifiedExpireAt TEXT NULL, PRIMARY KEY(MachineId,Temperature),
                    FOREIGN KEY(MachineId) REFERENCES Machines(Id) ON DELETE RESTRICT, FOREIGN KEY(LastTestId) REFERENCES Tests(Id) ON DELETE RESTRICT);
                INSERT INTO NumericTemperatureStatuses SELECT s.MachineId,n.Temperature,s.Status,s.LastTestId,s.ReceiptOrder,s.ReceivedAt,s.CandidateExpireAt,s.ValidityMinutes,s.QualifiedOrder,s.QualifiedExpireAt
                    FROM TemperatureStatuses s JOIN NumericTemperatureMap n ON n.Name=s.ConditionName;
                DROP TABLE TemperatureStatuses;
                ALTER TABLE NumericTemperatureStatuses RENAME TO TemperatureStatuses;
                CREATE INDEX IX_TemperatureStatuses_LastTestId ON TemperatureStatuses(LastTestId);
                DROP INDEX IX_RuleItems_StandardPartId_ConditionName_TestItemId;
                DROP INDEX IX_SpcStandardPartTest_SpcTestId_StandardPartId_ConditionName;
                ALTER TABLE RuleItems DROP COLUMN ConditionName;
                ALTER TABLE SpcStandardPartTest DROP COLUMN ConditionName;
                ALTER TABLE Machines RENAME COLUMN ConditionsConfigured TO TemperaturesConfigured;
                UPDATE Machines SET TemperaturesConfigured=1;
                INSERT INTO MachineStatuses(MachineId,Status,ReceiptOrder,Revision)
                    SELECT m.Id,4,0,'00000000-0000-0000-0000-000000000001' FROM Machines m
                    WHERE NOT EXISTS(SELECT 1 FROM MachineStatuses s WHERE s.MachineId=m.Id)
                    AND NOT EXISTS(SELECT 1 FROM MachineTemperatures t WHERE t.MachineId=m.Id AND t.IsEnabled=1);
                UPDATE MachineStatuses SET Status=4,ExpireAt=NULL,PassedAt=NULL
                    WHERE NOT EXISTS(SELECT 1 FROM MachineTemperatures t WHERE t.MachineId=MachineStatuses.MachineId AND t.IsEnabled=1);
                CREATE UNIQUE INDEX IX_RuleItems_StandardPartId_Temperature_TestItemId ON RuleItems(StandardPartId,Temperature,TestItemId);
                CREATE UNIQUE INDEX IX_SpcStandardPartTest_SpcTestId_StandardPartId_Temperature ON SpcStandardPartTest(SpcTestId,StandardPartId,Temperature);
                DROP TABLE RemovedTemperatureTests;
                DROP TABLE NumericTemperatureMap;
                DROP TABLE MachineConditions;
                DROP TABLE TestConditions;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MachineTemperatures");

            migrationBuilder.DropPrimaryKey(
                name: "PK_TemperatureStatuses",
                table: "TemperatureStatuses");

            migrationBuilder.DropIndex(
                name: "IX_SpcStandardPartTest_SpcTestId_StandardPartId_Temperature",
                table: "SpcStandardPartTest");

            migrationBuilder.DropIndex(
                name: "IX_RuleItems_StandardPartId_Temperature_TestItemId",
                table: "RuleItems");

            migrationBuilder.RenameColumn(
                name: "TemperaturesConfigured",
                table: "Machines",
                newName: "ConditionsConfigured");

            migrationBuilder.AddColumn<string>(
                name: "ConditionName",
                table: "TemperatureStatuses",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ConditionName",
                table: "SpcStandardPartTest",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ConditionName",
                table: "RuleItems",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddPrimaryKey(
                name: "PK_TemperatureStatuses",
                table: "TemperatureStatuses",
                columns: new[] { "MachineId", "ConditionName" });

            migrationBuilder.CreateTable(
                name: "TestConditions",
                columns: table => new
                {
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TestConditions", x => x.Name);
                });

            migrationBuilder.CreateTable(
                name: "MachineConditions",
                columns: table => new
                {
                    MachineId = table.Column<int>(type: "INTEGER", nullable: false),
                    ConditionName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MachineConditions", x => new { x.MachineId, x.ConditionName });
                    table.ForeignKey(
                        name: "FK_MachineConditions_Machines_MachineId",
                        column: x => x.MachineId,
                        principalTable: "Machines",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MachineConditions_TestConditions_ConditionName",
                        column: x => x.ConditionName,
                        principalTable: "TestConditions",
                        principalColumn: "Name",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SpcStandardPartTest_SpcTestId_StandardPartId_ConditionName",
                table: "SpcStandardPartTest",
                columns: new[] { "SpcTestId", "StandardPartId", "ConditionName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RuleItems_StandardPartId_ConditionName_TestItemId",
                table: "RuleItems",
                columns: new[] { "StandardPartId", "ConditionName", "TestItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MachineConditions_ConditionName",
                table: "MachineConditions",
                column: "ConditionName");
        }
    }
}
