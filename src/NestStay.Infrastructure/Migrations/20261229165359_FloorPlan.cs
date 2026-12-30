using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NestStay.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class FloorPlan : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Amenities",
                table: "Rooms",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Layout",
                table: "Rooms",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "Auto");

            migrationBuilder.AddColumn<string>(
                name: "PhotosJson",
                table: "Rooms",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<int>(
                name: "Position",
                table: "Rooms",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Side",
                table: "Rooms",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "Auto");

            migrationBuilder.AddColumn<DateOnly>(
                name: "ExpectedVacating",
                table: "Residents",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PhotoUrl",
                table: "Residents",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BedEvents",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RoomId = table.Column<int>(type: "int", nullable: false),
                    Bed = table.Column<int>(type: "int", nullable: false),
                    Action = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ResidentId = table.Column<int>(type: "int", nullable: true),
                    ResidentName = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Note = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    TenantId = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BedEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BedEvents_Rooms_RoomId",
                        column: x => x.RoomId,
                        principalTable: "Rooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BedHolds",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RoomId = table.Column<int>(type: "int", nullable: false),
                    Bed = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Note = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    TenantId = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BedHolds", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BedHolds_Rooms_RoomId",
                        column: x => x.RoomId,
                        principalTable: "Rooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BedEvents_RoomId",
                table: "BedEvents",
                column: "RoomId");

            migrationBuilder.CreateIndex(
                name: "IX_BedEvents_TenantId_RoomId_Id",
                table: "BedEvents",
                columns: new[] { "TenantId", "RoomId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_BedHolds_RoomId",
                table: "BedHolds",
                column: "RoomId");

            migrationBuilder.CreateIndex(
                name: "IX_BedHolds_TenantId_RoomId_Bed",
                table: "BedHolds",
                columns: new[] { "TenantId", "RoomId", "Bed" },
                unique: true);

            // Record the last known assignment, without inferring earlier transfers.
            migrationBuilder.Sql("""
                INSERT INTO "BedEvents" ("TenantId", "RoomId", "Bed", "ResidentId", "ResidentName", "Action", "Note")
                SELECT r."TenantId", r."RoomId", r."Bed", r."Id", r."Name",
                       CASE WHEN r."Status" = 'Active' THEN 'Existing allocation' ELSE 'Previous stay' END, ''
                FROM "Residents" r
                JOIN "Rooms" rm ON rm."Id" = r."RoomId" AND rm."TenantId" = r."TenantId"
                WHERE r."Bed" IS NOT NULL
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BedEvents");

            migrationBuilder.DropTable(
                name: "BedHolds");

            migrationBuilder.DropColumn(
                name: "Amenities",
                table: "Rooms");

            migrationBuilder.DropColumn(
                name: "Layout",
                table: "Rooms");

            migrationBuilder.DropColumn(
                name: "PhotosJson",
                table: "Rooms");

            migrationBuilder.DropColumn(
                name: "Position",
                table: "Rooms");

            migrationBuilder.DropColumn(
                name: "Side",
                table: "Rooms");

            migrationBuilder.DropColumn(
                name: "ExpectedVacating",
                table: "Residents");

            migrationBuilder.DropColumn(
                name: "PhotoUrl",
                table: "Residents");
        }
    }
}
