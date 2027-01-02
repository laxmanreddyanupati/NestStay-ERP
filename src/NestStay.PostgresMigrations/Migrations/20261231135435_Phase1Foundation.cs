using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NestStay.Infrastructure;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace NestStay.PostgresMigrations.Migrations;

[DbContext(typeof(NestStayDbContext))]
[Migration("20261231135435_Phase1Foundation")]
public partial class Phase1Foundation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateOnly>(name: "ExpiresOn", table: "ResidentDocuments", type: "date", nullable: true);
        migrationBuilder.AddColumn<string>(name: "StorageKey", table: "ResidentDocuments", type: "character varying(200)", maxLength: 200, nullable: true);
        migrationBuilder.CreateTable(name: "AutomationRuns", columns: table => new
        {
            Id = table.Column<int>(type: "integer", nullable: false).Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
            Key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
            PeriodKey = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
            Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
            Attempts = table.Column<int>(type: "integer", nullable: false), StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
            CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true), NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
            Summary = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false), TenantId = table.Column<int>(type: "integer", nullable: false),
            CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP")
        }, constraints: table => table.PrimaryKey("PK_AutomationRuns", x => x.Id));
        migrationBuilder.CreateTable(name: "AutomationSettings", columns: table => new
        {
            Id = table.Column<int>(type: "integer", nullable: false).Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
            Key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false), Enabled = table.Column<bool>(type: "boolean", nullable: false),
            DueDay = table.Column<int>(type: "integer", nullable: false), TenantId = table.Column<int>(type: "integer", nullable: false),
            CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP")
        }, constraints: table => table.PrimaryKey("PK_AutomationSettings", x => x.Id));
        migrationBuilder.CreateTable(name: "Notifications", columns: table => new
        {
            Id = table.Column<int>(type: "integer", nullable: false).Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
            Category = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false), Title = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
            Body = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false), ReadAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
            TenantId = table.Column<int>(type: "integer", nullable: false), CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP")
        }, constraints: table => table.PrimaryKey("PK_Notifications", x => x.Id));
        migrationBuilder.CreateTable(name: "OtpChallenges", columns: table => new
        {
            Id = table.Column<int>(type: "integer", nullable: false).Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
            UserId = table.Column<int>(type: "integer", nullable: false), CodeHash = table.Column<string>(type: "text", nullable: false),
            CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false), ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
            ConsumedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true), Attempts = table.Column<int>(type: "integer", nullable: false)
        }, constraints: table => { table.PrimaryKey("PK_OtpChallenges", x => x.Id); table.ForeignKey("FK_OtpChallenges_AspNetUsers_UserId", x => x.UserId, "AspNetUsers", "Id", onDelete: ReferentialAction.Cascade); });
        migrationBuilder.CreateIndex(name: "IX_AutomationRuns_TenantId_Key_PeriodKey", table: "AutomationRuns", columns: new[] { "TenantId", "Key", "PeriodKey" }, unique: true);
        migrationBuilder.CreateIndex(name: "IX_AutomationSettings_TenantId_Key", table: "AutomationSettings", columns: new[] { "TenantId", "Key" }, unique: true);
        migrationBuilder.CreateIndex(name: "IX_Notifications_TenantId_ReadAt_Id", table: "Notifications", columns: new[] { "TenantId", "ReadAt", "Id" });
        migrationBuilder.CreateIndex(name: "IX_OtpChallenges_UserId_CreatedAt", table: "OtpChallenges", columns: new[] { "UserId", "CreatedAt" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "AutomationRuns"); migrationBuilder.DropTable(name: "AutomationSettings"); migrationBuilder.DropTable(name: "Notifications"); migrationBuilder.DropTable(name: "OtpChallenges");
        migrationBuilder.DropColumn(name: "ExpiresOn", table: "ResidentDocuments"); migrationBuilder.DropColumn(name: "StorageKey", table: "ResidentDocuments");
    }
}
