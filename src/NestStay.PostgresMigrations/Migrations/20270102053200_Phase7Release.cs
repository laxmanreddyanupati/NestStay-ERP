using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NestStay.PostgresMigrations.Migrations
{
    /// <inheritdoc />
    public partial class Phase7Release : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TenantProfiles_CustomDomain",
                table: "TenantProfiles");

            migrationBuilder.AlterColumn<decimal>(
                name: "UnitCost",
                table: "StockBatches",
                type: "numeric(18,8)",
                precision: 18,
                scale: 8,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,4)",
                oldPrecision: 18,
                oldScale: 4);

            migrationBuilder.AddColumn<int>(
                name: "PropertyId",
                table: "Refunds",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PropertyId",
                table: "Receipts",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PropertyId",
                table: "Ledger",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PropertyId",
                table: "Invoices",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TemporaryPasswordUntil",
                table: "AspNetUsers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_TenantProfiles_CustomDomain",
                table: "TenantProfiles",
                column: "CustomDomain",
                unique: true,
                filter: "\"CustomDomain\" IS NOT NULL AND \"DomainVerifiedAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Refunds_PropertyId",
                table: "Refunds",
                column: "PropertyId");

            migrationBuilder.CreateIndex(
                name: "IX_Receipts_PropertyId",
                table: "Receipts",
                column: "PropertyId");

            migrationBuilder.CreateIndex(
                name: "IX_Ledger_PropertyId",
                table: "Ledger",
                column: "PropertyId");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_PropertyId",
                table: "Invoices",
                column: "PropertyId");

            migrationBuilder.AddForeignKey(
                name: "FK_Invoices_Properties_PropertyId",
                table: "Invoices",
                column: "PropertyId",
                principalTable: "Properties",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Ledger_Properties_PropertyId",
                table: "Ledger",
                column: "PropertyId",
                principalTable: "Properties",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Receipts_Properties_PropertyId",
                table: "Receipts",
                column: "PropertyId",
                principalTable: "Properties",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Refunds_Properties_PropertyId",
                table: "Refunds",
                column: "PropertyId",
                principalTable: "Properties",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Money recorded so far belongs to the property where the resident stayed on that day. Money taken before they moved in belongs to their first stay.
            migrationBuilder.Sql("""UPDATE "Invoices" m SET "PropertyId" = COALESCE((SELECT r."PropertyId" FROM "Occupancies" o JOIN "Rooms" r ON r."Id" = o."RoomId" WHERE o."ResidentId" = m."ResidentId" AND o."FromDate" <= COALESCE(m."PeriodStart", CAST(m."CreatedAt" AS date)) ORDER BY o."FromDate" DESC, o."Id" DESC LIMIT 1), (SELECT r."PropertyId" FROM "Occupancies" o JOIN "Rooms" r ON r."Id" = o."RoomId" WHERE o."ResidentId" = m."ResidentId" ORDER BY o."FromDate", o."Id" LIMIT 1), (SELECT r."PropertyId" FROM "Residents" p JOIN "Rooms" r ON r."Id" = p."RoomId" WHERE p."Id" = m."ResidentId"));""");
            migrationBuilder.Sql("""UPDATE "Receipts" m SET "PropertyId" = COALESCE((SELECT r."PropertyId" FROM "Occupancies" o JOIN "Rooms" r ON r."Id" = o."RoomId" WHERE o."ResidentId" = m."ResidentId" AND o."FromDate" <= COALESCE(m."ReceivedOn", CAST(m."CreatedAt" AS date)) ORDER BY o."FromDate" DESC, o."Id" DESC LIMIT 1), (SELECT r."PropertyId" FROM "Occupancies" o JOIN "Rooms" r ON r."Id" = o."RoomId" WHERE o."ResidentId" = m."ResidentId" ORDER BY o."FromDate", o."Id" LIMIT 1), (SELECT r."PropertyId" FROM "Residents" p JOIN "Rooms" r ON r."Id" = p."RoomId" WHERE p."Id" = m."ResidentId"));""");
            migrationBuilder.Sql("""UPDATE "Ledger" m SET "PropertyId" = COALESCE((SELECT r."PropertyId" FROM "Occupancies" o JOIN "Rooms" r ON r."Id" = o."RoomId" WHERE o."ResidentId" = m."ResidentId" AND o."FromDate" <= COALESCE(m."OccurredOn", CAST(m."CreatedAt" AS date)) ORDER BY o."FromDate" DESC, o."Id" DESC LIMIT 1), (SELECT r."PropertyId" FROM "Occupancies" o JOIN "Rooms" r ON r."Id" = o."RoomId" WHERE o."ResidentId" = m."ResidentId" ORDER BY o."FromDate", o."Id" LIMIT 1), (SELECT r."PropertyId" FROM "Residents" p JOIN "Rooms" r ON r."Id" = p."RoomId" WHERE p."Id" = m."ResidentId"));""");
            migrationBuilder.Sql("""UPDATE "Refunds" m SET "PropertyId" = COALESCE((SELECT r."PropertyId" FROM "Occupancies" o JOIN "Rooms" r ON r."Id" = o."RoomId" WHERE o."ResidentId" = m."ResidentId" AND o."FromDate" <= CAST(m."CreatedAt" AS date) ORDER BY o."FromDate" DESC, o."Id" DESC LIMIT 1), (SELECT r."PropertyId" FROM "Occupancies" o JOIN "Rooms" r ON r."Id" = o."RoomId" WHERE o."ResidentId" = m."ResidentId" ORDER BY o."FromDate", o."Id" LIMIT 1), (SELECT r."PropertyId" FROM "Residents" p JOIN "Rooms" r ON r."Id" = p."RoomId" WHERE p."Id" = m."ResidentId"));""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Invoices_Properties_PropertyId",
                table: "Invoices");

            migrationBuilder.DropForeignKey(
                name: "FK_Ledger_Properties_PropertyId",
                table: "Ledger");

            migrationBuilder.DropForeignKey(
                name: "FK_Receipts_Properties_PropertyId",
                table: "Receipts");

            migrationBuilder.DropForeignKey(
                name: "FK_Refunds_Properties_PropertyId",
                table: "Refunds");

            migrationBuilder.DropIndex(
                name: "IX_TenantProfiles_CustomDomain",
                table: "TenantProfiles");

            migrationBuilder.DropIndex(
                name: "IX_Refunds_PropertyId",
                table: "Refunds");

            migrationBuilder.DropIndex(
                name: "IX_Receipts_PropertyId",
                table: "Receipts");

            migrationBuilder.DropIndex(
                name: "IX_Ledger_PropertyId",
                table: "Ledger");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_PropertyId",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "PropertyId",
                table: "Refunds");

            migrationBuilder.DropColumn(
                name: "PropertyId",
                table: "Receipts");

            migrationBuilder.DropColumn(
                name: "PropertyId",
                table: "Ledger");

            migrationBuilder.DropColumn(
                name: "PropertyId",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "TemporaryPasswordUntil",
                table: "AspNetUsers");

            migrationBuilder.AlterColumn<decimal>(
                name: "UnitCost",
                table: "StockBatches",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,8)",
                oldPrecision: 18,
                oldScale: 8);

            migrationBuilder.CreateIndex(
                name: "IX_TenantProfiles_CustomDomain",
                table: "TenantProfiles",
                column: "CustomDomain",
                unique: true);
        }
    }
}
