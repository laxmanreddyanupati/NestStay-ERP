using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NestStay.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Phase5Completion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AutomationSettings_TenantId_Key",
                table: "AutomationSettings");

            migrationBuilder.DropIndex(
                name: "IX_AutomationRuns_TenantId_Key_PeriodKey",
                table: "AutomationRuns");

            migrationBuilder.AddColumn<string>(
                name: "Fallback",
                table: "NotificationDeliveries",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GroupKey",
                table: "NotificationDeliveries",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastEventAt",
                table: "NotificationDeliveries",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Page",
                table: "NotificationDeliveries",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ParametersJson",
                table: "NotificationDeliveries",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PropertyId",
                table: "NotificationDeliveries",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProviderId",
                table: "NotificationDeliveries",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Template",
                table: "NotificationDeliveries",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "UserId",
                table: "NotificationDeliveries",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "EnabledAt",
                table: "AutomationSettings",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RunMinute",
                table: "AutomationSettings",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ScopeId",
                table: "AutomationSettings",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "TimeZone",
                table: "AutomationSettings",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "Asia/Kolkata");

            migrationBuilder.AddColumn<int>(
                name: "Handled",
                table: "AutomationRuns",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "Manual",
                table: "AutomationRuns",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "ScopeId",
                table: "AutomationRuns",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "AgreementTemplate",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PropertyId = table.Column<int>(type: "int", nullable: false),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    Terms = table.Column<string>(type: "nvarchar(max)", maxLength: 6000, nullable: false),
                    Rules = table.Column<string>(type: "nvarchar(3000)", maxLength: 3000, nullable: false),
                    NoticeDays = table.Column<int>(type: "int", nullable: false),
                    TenantId = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgreementTemplate", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AgreementTemplate_Properties_PropertyId",
                        column: x => x.PropertyId,
                        principalTable: "Properties",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CommunicationPreference",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<int>(type: "int", nullable: false),
                    Email = table.Column<bool>(type: "bit", nullable: false),
                    Push = table.Column<bool>(type: "bit", nullable: false),
                    WhatsApp = table.Column<bool>(type: "bit", nullable: false),
                    Sms = table.Column<bool>(type: "bit", nullable: false),
                    ConsentedPhone = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                    QuietStart = table.Column<int>(type: "int", nullable: true),
                    QuietEnd = table.Column<int>(type: "int", nullable: true),
                    TimeZone = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    TenantId = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommunicationPreference", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CommunicationTemplate",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ScopeProperty = table.Column<int>(type: "int", nullable: false),
                    Key = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    Subject = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Body = table.Column<string>(type: "nvarchar(800)", maxLength: 800, nullable: false),
                    Channels = table.Column<string>(type: "nvarchar(48)", maxLength: 48, nullable: false),
                    Fallback = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    TenantId = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommunicationTemplate", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IdentityReview",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PropertyId = table.Column<int>(type: "int", nullable: false),
                    ResidentId = table.Column<int>(type: "int", nullable: false),
                    ConsentedBy = table.Column<int>(type: "int", nullable: false),
                    Consent = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    DocumentId = table.Column<int>(type: "int", nullable: true),
                    Method = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Reference = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    TenantId = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IdentityReview", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IdentityReview_Properties_PropertyId",
                        column: x => x.PropertyId,
                        principalTable: "Properties",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_IdentityReview_ResidentDocuments_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "ResidentDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_IdentityReview_Residents_ResidentId",
                        column: x => x.ResidentId,
                        principalTable: "Residents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProcessedEvent",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Key = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    SourceId = table.Column<int>(type: "int", nullable: false),
                    TenantId = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessedEvent", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PushDevice",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<int>(type: "int", nullable: false),
                    SessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EndpointHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    ProtectedEndpoint = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    LastAcceptedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    TenantId = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PushDevice", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PushDevice_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RentalAgreement",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PropertyId = table.Column<int>(type: "int", nullable: false),
                    ResidentId = table.Column<int>(type: "int", nullable: false),
                    DocumentId = table.Column<int>(type: "int", nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false),
                    Text = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    StartsOn = table.Column<DateOnly>(type: "date", nullable: false),
                    EndsOn = table.Column<DateOnly>(type: "date", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    AcknowledgedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ApprovedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RenewalRequestedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    TenantId = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RentalAgreement", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RentalAgreement_Properties_PropertyId",
                        column: x => x.PropertyId,
                        principalTable: "Properties",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RentalAgreement_ResidentDocuments_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "ResidentDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RentalAgreement_Residents_ResidentId",
                        column: x => x.ResidentId,
                        principalTable: "Residents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NotificationDeliveries_Channel_ProviderId",
                table: "NotificationDeliveries",
                columns: new[] { "Channel", "ProviderId" });

            migrationBuilder.CreateIndex(
                name: "IX_NotificationDeliveries_TenantId_GroupKey",
                table: "NotificationDeliveries",
                columns: new[] { "TenantId", "GroupKey" });

            migrationBuilder.CreateIndex(
                name: "IX_AutomationSettings_TenantId_ScopeId_Key",
                table: "AutomationSettings",
                columns: new[] { "TenantId", "ScopeId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AutomationRuns_Status_NextAttemptAt",
                table: "AutomationRuns",
                columns: new[] { "Status", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AutomationRuns_TenantId_ScopeId_Key_PeriodKey",
                table: "AutomationRuns",
                columns: new[] { "TenantId", "ScopeId", "Key", "PeriodKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AgreementTemplate_PropertyId",
                table: "AgreementTemplate",
                column: "PropertyId");

            migrationBuilder.CreateIndex(
                name: "IX_AgreementTemplate_TenantId_PropertyId",
                table: "AgreementTemplate",
                columns: new[] { "TenantId", "PropertyId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CommunicationPreference_TenantId_UserId",
                table: "CommunicationPreference",
                columns: new[] { "TenantId", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CommunicationTemplate_TenantId_ScopeProperty_Key",
                table: "CommunicationTemplate",
                columns: new[] { "TenantId", "ScopeProperty", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IdentityReview_DocumentId",
                table: "IdentityReview",
                column: "DocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_IdentityReview_PropertyId",
                table: "IdentityReview",
                column: "PropertyId");

            migrationBuilder.CreateIndex(
                name: "IX_IdentityReview_Reference",
                table: "IdentityReview",
                column: "Reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IdentityReview_ResidentId",
                table: "IdentityReview",
                column: "ResidentId");

            migrationBuilder.CreateIndex(
                name: "IX_IdentityReview_TenantId_ResidentId_Id",
                table: "IdentityReview",
                columns: new[] { "TenantId", "ResidentId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_ProcessedEvent_TenantId_Key_SourceId",
                table: "ProcessedEvent",
                columns: new[] { "TenantId", "Key", "SourceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PushDevice_EndpointHash",
                table: "PushDevice",
                column: "EndpointHash",
                unique: true,
                filter: "[EndpointHash] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PushDevice_TenantId_UserId_SessionId",
                table: "PushDevice",
                columns: new[] { "TenantId", "UserId", "SessionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PushDevice_UserId",
                table: "PushDevice",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_RentalAgreement_DocumentId",
                table: "RentalAgreement",
                column: "DocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_RentalAgreement_PropertyId",
                table: "RentalAgreement",
                column: "PropertyId");

            migrationBuilder.CreateIndex(
                name: "IX_RentalAgreement_ResidentId",
                table: "RentalAgreement",
                column: "ResidentId");

            migrationBuilder.CreateIndex(
                name: "IX_RentalAgreement_TenantId_DocumentId",
                table: "RentalAgreement",
                columns: new[] { "TenantId", "DocumentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RentalAgreement_TenantId_PropertyId_Status_EndsOn",
                table: "RentalAgreement",
                columns: new[] { "TenantId", "PropertyId", "Status", "EndsOn" });

            migrationBuilder.CreateIndex(
                name: "IX_RentalAgreement_TenantId_ResidentId_Version",
                table: "RentalAgreement",
                columns: new[] { "TenantId", "ResidentId", "Version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AgreementTemplate");

            migrationBuilder.DropTable(
                name: "CommunicationPreference");

            migrationBuilder.DropTable(
                name: "CommunicationTemplate");

            migrationBuilder.DropTable(
                name: "IdentityReview");

            migrationBuilder.DropTable(
                name: "ProcessedEvent");

            migrationBuilder.DropTable(
                name: "PushDevice");

            migrationBuilder.DropTable(
                name: "RentalAgreement");

            migrationBuilder.DropIndex(
                name: "IX_NotificationDeliveries_Channel_ProviderId",
                table: "NotificationDeliveries");

            migrationBuilder.DropIndex(
                name: "IX_NotificationDeliveries_TenantId_GroupKey",
                table: "NotificationDeliveries");

            migrationBuilder.DropIndex(
                name: "IX_AutomationSettings_TenantId_ScopeId_Key",
                table: "AutomationSettings");

            migrationBuilder.DropIndex(
                name: "IX_AutomationRuns_Status_NextAttemptAt",
                table: "AutomationRuns");

            migrationBuilder.DropIndex(
                name: "IX_AutomationRuns_TenantId_ScopeId_Key_PeriodKey",
                table: "AutomationRuns");

            migrationBuilder.DropColumn(
                name: "Fallback",
                table: "NotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "GroupKey",
                table: "NotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "LastEventAt",
                table: "NotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "Page",
                table: "NotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "ParametersJson",
                table: "NotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "PropertyId",
                table: "NotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "ProviderId",
                table: "NotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "Template",
                table: "NotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "UserId",
                table: "NotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "EnabledAt",
                table: "AutomationSettings");

            migrationBuilder.DropColumn(
                name: "RunMinute",
                table: "AutomationSettings");

            migrationBuilder.DropColumn(
                name: "ScopeId",
                table: "AutomationSettings");

            migrationBuilder.DropColumn(
                name: "TimeZone",
                table: "AutomationSettings");

            migrationBuilder.DropColumn(
                name: "Handled",
                table: "AutomationRuns");

            migrationBuilder.DropColumn(
                name: "Manual",
                table: "AutomationRuns");

            migrationBuilder.DropColumn(
                name: "ScopeId",
                table: "AutomationRuns");

            migrationBuilder.CreateIndex(
                name: "IX_AutomationSettings_TenantId_Key",
                table: "AutomationSettings",
                columns: new[] { "TenantId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AutomationRuns_TenantId_Key_PeriodKey",
                table: "AutomationRuns",
                columns: new[] { "TenantId", "Key", "PeriodKey" },
                unique: true);
        }
    }
}
