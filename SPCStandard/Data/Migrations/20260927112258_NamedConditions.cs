using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SPCStandard.Data.Migrations
{
    /// <inheritdoc />
    public partial class NamedConditions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SpcStandardPartTest_SpcTestId_StandardPartId_Temperature",
                table: "SpcStandardPartTest");

            migrationBuilder.DropIndex(
                name: "IX_RuleItems_StandardPartId_Temperature_TestItemId",
                table: "RuleItems");

            migrationBuilder.Sql("""
                ALTER TABLE RuleItems ADD COLUMN ConditionName TEXT NOT NULL DEFAULT '25';
                ALTER TABLE SpcStandardPartTest ADD COLUMN ConditionName TEXT NOT NULL DEFAULT '25';
                ALTER TABLE Machines ADD COLUMN ConditionsConfigured INTEGER NOT NULL DEFAULT 0;
                UPDATE RuleItems SET ConditionName = CASE WHEN instr(Temperature,'.') > 0 THEN rtrim(rtrim(Temperature,'0'),'.') ELSE Temperature END;
                UPDATE SpcStandardPartTest SET ConditionName = CASE WHEN instr(Temperature,'.') > 0 THEN rtrim(rtrim(Temperature,'0'),'.') ELSE Temperature END;
                CREATE TABLE NamedTemperatureStatuses (
                    MachineId INTEGER NOT NULL, ConditionName TEXT NOT NULL, Temperature TEXT NOT NULL,
                    Status INTEGER NOT NULL, LastTestId INTEGER NULL, ReceiptOrder INTEGER NOT NULL,
                    ReceivedAt TEXT NOT NULL, CandidateExpireAt TEXT NULL, ValidityMinutes INTEGER NOT NULL,
                    QualifiedOrder INTEGER NOT NULL, QualifiedExpireAt TEXT NULL,
                    PRIMARY KEY (MachineId,ConditionName),
                    FOREIGN KEY (MachineId) REFERENCES Machines(Id) ON DELETE RESTRICT,
                    FOREIGN KEY (LastTestId) REFERENCES Tests(Id) ON DELETE RESTRICT);
                INSERT INTO NamedTemperatureStatuses
                SELECT MachineId, CASE WHEN instr(Temperature,'.') > 0 THEN rtrim(rtrim(Temperature,'0'),'.') ELSE Temperature END,
                    Temperature,Status,LastTestId,ReceiptOrder,ReceivedAt,CandidateExpireAt,ValidityMinutes,QualifiedOrder,QualifiedExpireAt
                FROM TemperatureStatuses;
                DROP TABLE TemperatureStatuses;
                ALTER TABLE NamedTemperatureStatuses RENAME TO TemperatureStatuses;
                CREATE INDEX IX_TemperatureStatuses_LastTestId ON TemperatureStatuses(LastTestId);
                """);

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
            migrationBuilder.Sql("""
                INSERT INTO TestConditions(Name) SELECT ConditionName FROM RuleItems
                UNION SELECT ConditionName FROM SpcStandardPartTest UNION SELECT ConditionName FROM TemperatureStatuses;
                INSERT OR IGNORE INTO TestConditions(Name)
                SELECT trim(value) FROM Machines, json_each('["' || replace(RequiredTemperatures,',','","') || '"]');
                INSERT INTO MachineConditions(MachineId,ConditionName,IsEnabled)
                SELECT Machines.Id,trim(value),1 FROM Machines, json_each('["' || replace(RequiredTemperatures,',','","') || '"]');
                UPDATE Machines SET ConditionsConfigured=1;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MachineConditions");

            migrationBuilder.DropTable(
                name: "TestConditions");

            migrationBuilder.DropPrimaryKey(
                name: "PK_TemperatureStatuses",
                table: "TemperatureStatuses");

            migrationBuilder.DropIndex(
                name: "IX_SpcStandardPartTest_SpcTestId_StandardPartId_ConditionName",
                table: "SpcStandardPartTest");

            migrationBuilder.DropIndex(
                name: "IX_RuleItems_StandardPartId_ConditionName_TestItemId",
                table: "RuleItems");

            migrationBuilder.DropColumn(
                name: "ConditionName",
                table: "TemperatureStatuses");

            migrationBuilder.DropColumn(
                name: "ConditionName",
                table: "SpcStandardPartTest");

            migrationBuilder.DropColumn(
                name: "ConditionName",
                table: "RuleItems");

            migrationBuilder.DropColumn(
                name: "ConditionsConfigured",
                table: "Machines");

            migrationBuilder.AddPrimaryKey(
                name: "PK_TemperatureStatuses",
                table: "TemperatureStatuses",
                columns: new[] { "MachineId", "Temperature" });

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
        }
    }
}
