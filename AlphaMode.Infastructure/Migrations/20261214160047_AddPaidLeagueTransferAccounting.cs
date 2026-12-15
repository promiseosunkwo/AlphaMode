using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaMode.Infastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPaidLeagueTransferAccounting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PaidLeagueTransferTermsId",
                table: "ManualPaymentReconciliationCases",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PaidLeagueTransferTerms",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InvitationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OriginalReceiptId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OperatingEntityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DestinationAccountRevisionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TopUpRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DestinationRegistrationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    OriginalCredit = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    DestinationFee = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    CreditAllocation = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    TopUp = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    RefundObligation = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ApprovedBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ApprovedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ConsentedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CommittedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaidLeagueTransferTerms", x => x.Id);
                    table.CheckConstraint("CK_PaidLeagueTransferTerms_Amounts", "[OriginalCredit] > 0 AND [DestinationFee] >= 0 AND [CreditAllocation] >= 0 AND [TopUp] >= 0 AND [RefundObligation] >= 0 AND ([TopUp] = 0 OR [RefundObligation] = 0) AND [OriginalCredit] = [CreditAllocation] + [RefundObligation] AND [DestinationFee] = [CreditAllocation] + [TopUp]");
                    table.CheckConstraint("CK_PaidLeagueTransferTerms_State", "[Revision] > 0 AND LEN([ApprovedBy]) > 0 AND LEN([Reason]) > 0 AND (([DestinationFee] = 0 AND [DestinationAccountRevisionId] IS NULL) OR ([DestinationFee] > 0 AND [DestinationAccountRevisionId] IS NOT NULL)) AND ([ConsentedAtUtc] IS NULL OR [ConsentedAtUtc] >= [ApprovedAtUtc]) AND ([TopUpRequestId] IS NULL OR ([TopUp] > 0 AND [ConsentedAtUtc] IS NOT NULL)) AND (([CommittedAtUtc] IS NULL AND [DestinationRegistrationId] IS NULL) OR ([CommittedAtUtc] IS NOT NULL AND [DestinationRegistrationId] IS NOT NULL AND [ConsentedAtUtc] IS NOT NULL AND [CommittedAtUtc] >= [ConsentedAtUtc]))");
                    table.ForeignKey(
                        name: "FK_PaidLeagueTransferTerms_BankReceiptClaims_OriginalReceiptId",
                        column: x => x.OriginalReceiptId,
                        principalTable: "BankReceiptClaims",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaidLeagueTransferTerms_ManualPaymentRequests_TopUpRequestId",
                        column: x => x.TopUpRequestId,
                        principalTable: "ManualPaymentRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaidLeagueTransferTerms_PaymentOperatingEntities_OperatingEntityId",
                        column: x => x.OperatingEntityId,
                        principalTable: "PaymentOperatingEntities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaidLeagueTransferTerms_ReceivingBankAccountRevisions_DestinationAccountRevisionId",
                        column: x => x.DestinationAccountRevisionId,
                        principalTable: "ReceivingBankAccountRevisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaidLeagueTransferTerms_TournamentInvitations_InvitationId",
                        column: x => x.InvitationId,
                        principalTable: "TournamentInvitations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaidLeagueTransferTerms_TournamentRegistrations_DestinationRegistrationId",
                        column: x => x.DestinationRegistrationId,
                        principalTable: "TournamentRegistrations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ManualPaymentReconciliationCases_PaidLeagueTransferTermsId",
                table: "ManualPaymentReconciliationCases",
                column: "PaidLeagueTransferTermsId",
                unique: true,
                filter: "[PaidLeagueTransferTermsId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PaidLeagueTransferTerms_DestinationAccountRevisionId",
                table: "PaidLeagueTransferTerms",
                column: "DestinationAccountRevisionId");

            migrationBuilder.CreateIndex(
                name: "IX_PaidLeagueTransferTerms_DestinationRegistrationId",
                table: "PaidLeagueTransferTerms",
                column: "DestinationRegistrationId");

            migrationBuilder.CreateIndex(
                name: "IX_PaidLeagueTransferTerms_InvitationId",
                table: "PaidLeagueTransferTerms",
                column: "InvitationId",
                unique: true,
                filter: "[CommittedAtUtc] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PaidLeagueTransferTerms_InvitationId_Revision",
                table: "PaidLeagueTransferTerms",
                columns: new[] { "InvitationId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PaidLeagueTransferTerms_OperatingEntityId",
                table: "PaidLeagueTransferTerms",
                column: "OperatingEntityId");

            migrationBuilder.CreateIndex(
                name: "IX_PaidLeagueTransferTerms_OriginalReceiptId",
                table: "PaidLeagueTransferTerms",
                column: "OriginalReceiptId",
                unique: true,
                filter: "[CommittedAtUtc] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PaidLeagueTransferTerms_TopUpRequestId",
                table: "PaidLeagueTransferTerms",
                column: "TopUpRequestId",
                unique: true,
                filter: "[TopUpRequestId] IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_ManualPaymentReconciliationCases_PaidLeagueTransferTerms_PaidLeagueTransferTermsId",
                table: "ManualPaymentReconciliationCases",
                column: "PaidLeagueTransferTermsId",
                principalTable: "PaidLeagueTransferTerms",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ManualPaymentReconciliationCases_PaidLeagueTransferTerms_PaidLeagueTransferTermsId",
                table: "ManualPaymentReconciliationCases");

            migrationBuilder.DropTable(
                name: "PaidLeagueTransferTerms");

            migrationBuilder.DropIndex(
                name: "IX_ManualPaymentReconciliationCases_PaidLeagueTransferTermsId",
                table: "ManualPaymentReconciliationCases");

            migrationBuilder.DropColumn(
                name: "PaidLeagueTransferTermsId",
                table: "ManualPaymentReconciliationCases");
        }
    }
}
