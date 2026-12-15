using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaMode.Infastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSettlementProvenance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte>(
                name: "SettlementIntent",
                table: "ManualPaymentRequests",
                type: "tinyint",
                nullable: false,
                defaultValue: (byte)0);

            migrationBuilder.AddColumn<byte>(
                name: "SettlementProvenance",
                table: "BankReceiptClaims",
                type: "tinyint",
                nullable: false,
                defaultValue: (byte)0);

            migrationBuilder.CreateTable(
                name: "PilotReceivingAccountFixtures",
                columns: table => new
                {
                    ReceivingBankAccountRevisionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FixtureId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProvisionedByAdminId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ProvisionedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PilotReceivingAccountFixtures", x => x.ReceivingBankAccountRevisionId);
                    table.CheckConstraint("CK_PilotReceivingAccountFixtures_Provisioning", "LEN(LTRIM(RTRIM([ProvisionedByAdminId]))) > 0 AND DATEPART(TZOFFSET, [ProvisionedAtUtc]) = 0");
                    table.ForeignKey(
                        name: "FK_PilotReceivingAccountFixtures_ReceivingBankAccountRevisions_ReceivingBankAccountRevisionId",
                        column: x => x.ReceivingBankAccountRevisionId,
                        principalTable: "ReceivingBankAccountRevisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_ManualPaymentRequests_SettlementIntent",
                table: "ManualPaymentRequests",
                sql: "[SettlementIntent] IN (0, 1)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_BankReceiptClaims_SettlementProvenance",
                table: "BankReceiptClaims",
                sql: "[SettlementProvenance] IN (0, 1, 2)");

            migrationBuilder.CreateIndex(
                name: "IX_PilotReceivingAccountFixtures_FixtureId",
                table: "PilotReceivingAccountFixtures",
                column: "FixtureId",
                unique: true);

            InstallGuards(migrationBuilder);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM dbo.PilotReceivingAccountFixtures)
                   OR EXISTS (SELECT 1 FROM dbo.ManualPaymentRequests WHERE SettlementIntent <> 0)
                   OR EXISTS (SELECT 1 FROM dbo.BankReceiptClaims WHERE SettlementProvenance <> 0)
                    THROW 51040, 'Settlement evidence would be lost. Preserve the upgraded schema.', 1;
                """);
            foreach (var trigger in new[]
            {
                "TR_PilotReceivingAccountFixtures_Settlement", "TR_ReceivingBankAccountRevisions_PilotFixture",
                "TR_ManualPaymentRequests_Settlement", "TR_BankReceiptClaims_Settlement",
                "TR_PaidLeagueTransferTerms_Settlement", "TR_ManualPaymentReconciliationCases_Settlement",
                "TR_ManualPaymentReconciliationEvents_Settlement"
            })
                migrationBuilder.Sql($"DROP TRIGGER dbo.[{trigger}];");

            migrationBuilder.DropTable(
                name: "PilotReceivingAccountFixtures");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ManualPaymentRequests_SettlementIntent",
                table: "ManualPaymentRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_BankReceiptClaims_SettlementProvenance",
                table: "BankReceiptClaims");

            migrationBuilder.DropColumn(
                name: "SettlementIntent",
                table: "ManualPaymentRequests");

            migrationBuilder.DropColumn(
                name: "SettlementProvenance",
                table: "BankReceiptClaims");
        }
    }
}
