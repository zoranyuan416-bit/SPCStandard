using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SPCStandard.Data.Migrations
{
    public partial class XmlCollectionStatus : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LastSuccessFile",
                table: "XmlCollectionSettings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastSuccessAt",
                table: "XmlCollectionSettings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastFailedFile",
                table: "XmlCollectionSettings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastFailedAt",
                table: "XmlCollectionSettings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LastObservedFileCount",
                table: "XmlCollectionSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "LastSuccessFile", table: "XmlCollectionSettings");
            migrationBuilder.DropColumn(name: "LastSuccessAt", table: "XmlCollectionSettings");
            migrationBuilder.DropColumn(name: "LastFailedFile", table: "XmlCollectionSettings");
            migrationBuilder.DropColumn(name: "LastFailedAt", table: "XmlCollectionSettings");
            migrationBuilder.DropColumn(name: "LastObservedFileCount", table: "XmlCollectionSettings");
        }
    }
}
