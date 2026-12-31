using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SPCStandard.Data.Migrations
{
    /// <inheritdoc />
    public partial class ProductDayChartBaselines : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProductDayChartBaselines",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ProductName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    TesterName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    SiteName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    TestNest = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Temperature = table.Column<decimal>(type: "TEXT", nullable: false),
                    Parameter = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Unit = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    CL = table.Column<decimal>(type: "TEXT", nullable: false),
                    Sigma = table.Column<decimal>(type: "TEXT", nullable: false),
                    MinimumSamples = table.Column<int>(type: "INTEGER", nullable: false),
                    Version = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 400, nullable: false),
                    EffectiveFromUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    EffectiveToUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductDayChartBaselines", x => x.Id);
                    table.CheckConstraint("CK_ProductDayChartBaseline_EffectiveRange", "EffectiveToUtc IS NULL OR EffectiveToUtc > EffectiveFromUtc");
                    table.CheckConstraint("CK_ProductDayChartBaseline_MinimumSamples", "MinimumSamples > 0");
                    table.CheckConstraint("CK_ProductDayChartBaseline_Sigma", "Sigma > 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProductDayChartBaselines_ProductName_TesterName_SiteName_TestNest_Temperature_Parameter_Unit_EffectiveFromUtc_EffectiveToUtc",
                table: "ProductDayChartBaselines",
                columns: new[] { "ProductName", "TesterName", "SiteName", "TestNest", "Temperature", "Parameter", "Unit", "EffectiveFromUtc", "EffectiveToUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProductDayChartBaselines");
        }
    }
}
