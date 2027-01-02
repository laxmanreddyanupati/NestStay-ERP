using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NestStay.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PerformanceIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_RefreshTokens_UserId",
                table: "RefreshTokens");

            // SQL Server cannot alter Status while the filtered bed-allocation index depends on it.
            migrationBuilder.DropIndex(
                name: "IX_Residents_TenantId_RoomId_Bed",
                table: "Residents");

            migrationBuilder.AlterColumn<string>(
                name: "Status",
                table: "Residents",
                type: "nvarchar(450)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.CreateIndex(
                name: "IX_Residents_TenantId_RoomId_Bed",
                table: "Residents",
                columns: new[] { "TenantId", "RoomId", "Bed" },
                unique: true,
                filter: "[Status] = 'Active' AND [RoomId] IS NOT NULL AND [Bed] IS NOT NULL");

            migrationBuilder.AlterColumn<string>(
                name: "TokenHash",
                table: "RefreshTokens",
                type: "nvarchar(450)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AlterColumn<string>(
                name: "Status",
                table: "Records",
                type: "nvarchar(450)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AlterColumn<string>(
                name: "Module",
                table: "Records",
                type: "nvarchar(450)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.CreateIndex(
                name: "IX_Residents_TenantId_Status_JoinedOn",
                table: "Residents",
                columns: new[] { "TenantId", "Status", "JoinedOn" });

            migrationBuilder.CreateIndex(
                name: "IX_RefreshTokens_TokenHash",
                table: "RefreshTokens",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RefreshTokens_UserId_RevokedAt",
                table: "RefreshTokens",
                columns: new[] { "UserId", "RevokedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Records_TenantId_Module_Status_RecordDate",
                table: "Records",
                columns: new[] { "TenantId", "Module", "Status", "RecordDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Records_TenantId_ResidentId_Module_Status",
                table: "Records",
                columns: new[] { "TenantId", "ResidentId", "Module", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_TenantId_InvoiceId",
                table: "Payments",
                columns: new[] { "TenantId", "InvoiceId" });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_TenantId_PaidOn",
                table: "Payments",
                columns: new[] { "TenantId", "PaidOn" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Residents_TenantId_Status_JoinedOn",
                table: "Residents");

            migrationBuilder.DropIndex(
                name: "IX_RefreshTokens_TokenHash",
                table: "RefreshTokens");

            migrationBuilder.DropIndex(
                name: "IX_RefreshTokens_UserId_RevokedAt",
                table: "RefreshTokens");

            migrationBuilder.DropIndex(
                name: "IX_Records_TenantId_Module_Status_RecordDate",
                table: "Records");

            migrationBuilder.DropIndex(
                name: "IX_Records_TenantId_ResidentId_Module_Status",
                table: "Records");

            migrationBuilder.DropIndex(
                name: "IX_Payments_TenantId_InvoiceId",
                table: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_Payments_TenantId_PaidOn",
                table: "Payments");

            // SQL Server cannot alter Status while the filtered bed-allocation index depends on it.
            migrationBuilder.DropIndex(
                name: "IX_Residents_TenantId_RoomId_Bed",
                table: "Residents");

            migrationBuilder.AlterColumn<string>(
                name: "Status",
                table: "Residents",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(450)");

            migrationBuilder.CreateIndex(
                name: "IX_Residents_TenantId_RoomId_Bed",
                table: "Residents",
                columns: new[] { "TenantId", "RoomId", "Bed" },
                unique: true,
                filter: "[Status] = 'Active' AND [RoomId] IS NOT NULL AND [Bed] IS NOT NULL");

            migrationBuilder.AlterColumn<string>(
                name: "TokenHash",
                table: "RefreshTokens",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(450)");

            migrationBuilder.AlterColumn<string>(
                name: "Status",
                table: "Records",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(450)");

            migrationBuilder.AlterColumn<string>(
                name: "Module",
                table: "Records",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(450)");

            migrationBuilder.CreateIndex(
                name: "IX_RefreshTokens_UserId",
                table: "RefreshTokens",
                column: "UserId");
        }
    }
}
