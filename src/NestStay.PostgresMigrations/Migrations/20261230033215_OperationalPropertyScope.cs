using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NestStay.PostgresMigrations.Migrations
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
                type: "integer",
                nullable: true);
            migrationBuilder.Sql("UPDATE \"Records\" o SET \"PropertyId\"=room.\"PropertyId\" FROM \"Residents\" r JOIN \"Rooms\" room ON room.\"Id\"=r.\"RoomId\" AND room.\"TenantId\"=r.\"TenantId\" WHERE r.\"Id\"=o.\"ResidentId\" AND r.\"TenantId\"=o.\"TenantId\";");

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
