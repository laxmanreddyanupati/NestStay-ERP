using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NestStay.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class OperationalPropertyScope : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {

            migrationBuilder.AddColumn<int>(
                name: "PropertyId",
                table: "Records",
                type: "int",
                nullable: true);
            migrationBuilder.Sql("UPDATE o SET PropertyId = room.PropertyId FROM Records o JOIN Residents r ON r.Id=o.ResidentId AND r.TenantId=o.TenantId JOIN Rooms room ON room.Id=r.RoomId AND room.TenantId=o.TenantId;");

            migrationBuilder.CreateIndex(
                name: "IX_Records_PropertyId",
                table: "Records",
                column: "PropertyId");

            migrationBuilder.CreateIndex(
                name: "IX_Records_TenantId_PropertyId",
                table: "Records",
                columns: new[] { "TenantId", "PropertyId" });

            migrationBuilder.AddForeignKey(
                name: "FK_Records_Properties_PropertyId",
                table: "Records",
                column: "PropertyId",
                principalTable: "Properties",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Records_Properties_PropertyId",
                table: "Records");

            migrationBuilder.DropIndex(
                name: "IX_Records_PropertyId",
                table: "Records");

            migrationBuilder.DropIndex(
                name: "IX_Records_TenantId_PropertyId",
                table: "Records");

            migrationBuilder.DropColumn(
                name: "PropertyId",
                table: "Records");

        }
    }
}
