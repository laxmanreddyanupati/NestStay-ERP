using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NestStay.PostgresMigrations.Migrations
{
    /// <inheritdoc />
    public partial class Phase5Completion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Handled",
                table: "AutomationRuns",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_AutomationRuns_Status_NextAttemptAt",
                table: "AutomationRuns",
                columns: new[] { "Status", "NextAttemptAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AutomationRuns_Status_NextAttemptAt",
                table: "AutomationRuns");

            migrationBuilder.DropColumn(
                name: "Handled",
                table: "AutomationRuns");
        }
    }
}
