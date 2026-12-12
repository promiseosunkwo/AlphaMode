using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaMode.Infastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddManualBankTransferFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReceivingBankAccounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Nickname = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    BankInstitutionCode = table.Column<string>(type: "varchar(6)", unicode: false, maxLength: 6, nullable: false),
                    AccountNumberFingerprint = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CoordinationToken = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CurrentRevision = table.Column<int>(type: "int", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReceivingBankAccounts", x => x.Id);
                    table.UniqueConstraint("AK_ReceivingBankAccounts_Id_BankInstitutionCode", x => new { x.Id, x.BankInstitutionCode });
                    table.CheckConstraint("CK_ReceivingBankAccounts_InstitutionCode", "DATALENGTH([BankInstitutionCode]) = 6 AND [BankInstitutionCode] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9]%'");
                    table.CheckConstraint("CK_ReceivingBankAccounts_State", "[Status] BETWEEN 0 AND 2 AND [CurrentRevision] > 0");
                });

            migrationBuilder.CreateTable(
                name: "TournamentEntryHolds",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TournamentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlayerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    HeldAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ExpiresAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReleasedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TournamentEntryHolds", x => x.Id);
                    table.UniqueConstraint("AK_TournamentEntryHolds_TournamentId_PlayerId_Id", x => new { x.TournamentId, x.PlayerId, x.Id });
                    table.CheckConstraint("CK_TournamentEntryHolds_Dates", "[ExpiresAtUtc] > [HeldAtUtc] AND ([ReleasedAtUtc] IS NULL OR [ReleasedAtUtc] >= [HeldAtUtc])");
                    table.ForeignKey(
                        name: "FK_TournamentEntryHolds_Players_PlayerId",
                        column: x => x.PlayerId,
                        principalTable: "Players",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TournamentEntryHolds_Tournaments_TournamentId",
                        column: x => x.TournamentId,
                        principalTable: "Tournaments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReceivingBankAccountRevisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReceivingBankAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RevisionNumber = table.Column<int>(type: "int", nullable: false),
                    BankName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    BankCode = table.Column<string>(type: "varchar(6)", unicode: false, maxLength: 6, nullable: false),
                    AccountNumber = table.Column<string>(type: "varchar(34)", unicode: false, maxLength: 34, nullable: false),
                    AccountHolder = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    Currency = table.Column<string>(type: "varchar(3)", unicode: false, maxLength: 3, nullable: false),
                    CreatedByAdminId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReceivingBankAccountRevisions", x => x.Id);
                    table.UniqueConstraint("AK_ReceivingBankAccountRevisions_ReceivingBankAccountId_Id", x => new { x.ReceivingBankAccountId, x.Id });
                    table.CheckConstraint("CK_ReceivingBankAccountRevisions_Revision", "[RevisionNumber] > 0");
                    table.ForeignKey(
                        name: "FK_ReceivingBankAccountRevisions_ReceivingBankAccounts_ReceivingBankAccountId_BankCode",
                        columns: x => new { x.ReceivingBankAccountId, x.BankCode },
                        principalTable: "ReceivingBankAccounts",
                        principalColumns: new[] { "Id", "BankInstitutionCode" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ManualPaymentRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TournamentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlayerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReceivingBankAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReceivingBankAccountRevisionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TournamentEntryHoldId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LeagueSeatReservationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TournamentRegistrationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Reference = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false, collation: "Latin1_General_100_CI_AS"),
                    ExpectedAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "varchar(3)", unicode: false, maxLength: 3, nullable: false),
                    BankName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    BankCode = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    AccountNumber = table.Column<string>(type: "varchar(34)", unicode: false, maxLength: 34, nullable: false),
                    AccountHolder = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    Instructions = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    FulfilmentStatus = table.Column<int>(type: "int", nullable: false),
                    IssuedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    PaymentDeadlineUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    VerificationHoldUntilUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ManualPaymentRequests", x => x.Id);
                    table.UniqueConstraint("AK_ManualPaymentRequests_ReceivingBankAccountId_Id", x => new { x.ReceivingBankAccountId, x.Id });
                    table.CheckConstraint("CK_ManualPaymentRequests_Amount", "[ExpectedAmount] > 0");
                    table.CheckConstraint("CK_ManualPaymentRequests_Dates", "[PaymentDeadlineUtc] > [IssuedAtUtc] AND ([VerificationHoldUntilUtc] IS NULL OR [VerificationHoldUntilUtc] >= [PaymentDeadlineUtc])");
                    table.CheckConstraint("CK_ManualPaymentRequests_Hold", "([TournamentEntryHoldId] IS NULL AND [LeagueSeatReservationId] IS NOT NULL) OR ([TournamentEntryHoldId] IS NOT NULL AND [LeagueSeatReservationId] IS NULL)");
                    table.CheckConstraint("CK_ManualPaymentRequests_State", "[Status] BETWEEN 0 AND 6 AND [FulfilmentStatus] BETWEEN 0 AND 3 AND ([FulfilmentStatus] NOT IN (1, 2) OR [Status] = 3) AND ([FulfilmentStatus] <> 1 OR [TournamentRegistrationId] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_ManualPaymentRequests_LeagueSeatReservations_LeagueSeatReservationId",
                        column: x => x.LeagueSeatReservationId,
                        principalTable: "LeagueSeatReservations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ManualPaymentRequests_Players_PlayerId",
                        column: x => x.PlayerId,
                        principalTable: "Players",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ManualPaymentRequests_ReceivingBankAccountRevisions_ReceivingBankAccountId_ReceivingBankAccountRevisionId",
                        columns: x => new { x.ReceivingBankAccountId, x.ReceivingBankAccountRevisionId },
                        principalTable: "ReceivingBankAccountRevisions",
                        principalColumns: new[] { "ReceivingBankAccountId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ManualPaymentRequests_TournamentEntryHolds_TournamentId_PlayerId_TournamentEntryHoldId",
                        columns: x => new { x.TournamentId, x.PlayerId, x.TournamentEntryHoldId },
                        principalTable: "TournamentEntryHolds",
                        principalColumns: new[] { "TournamentId", "PlayerId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ManualPaymentRequests_TournamentRegistrations_TournamentRegistrationId",
                        column: x => x.TournamentRegistrationId,
                        principalTable: "TournamentRegistrations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ManualPaymentRequests_Tournaments_TournamentId",
                        column: x => x.TournamentId,
                        principalTable: "Tournaments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReceivingBankAccountVerifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReceivingBankAccountRevisionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VerifiedByAdminId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    VerifiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Method = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    EvidenceReference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReceivingBankAccountVerifications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReceivingBankAccountVerifications_ReceivingBankAccountRevisions_ReceivingBankAccountRevisionId",
                        column: x => x.ReceivingBankAccountRevisionId,
                        principalTable: "ReceivingBankAccountRevisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TournamentManualPaymentSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TournamentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReceivingBankAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReceivingBankAccountRevisionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Currency = table.Column<string>(type: "varchar(3)", unicode: false, maxLength: 3, nullable: false),
                    PaymentWindowHours = table.Column<int>(type: "int", nullable: false),
                    VerificationGraceHours = table.Column<int>(type: "int", nullable: false),
                    Instructions = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TournamentManualPaymentSettings", x => x.Id);
                    table.CheckConstraint("CK_TournamentManualPaymentSettings_Windows", "[PaymentWindowHours] > 0 AND [VerificationGraceHours] >= 0");
                    table.ForeignKey(
                        name: "FK_TournamentManualPaymentSettings_ReceivingBankAccountRevisions_ReceivingBankAccountId_ReceivingBankAccountRevisionId",
                        columns: x => new { x.ReceivingBankAccountId, x.ReceivingBankAccountRevisionId },
                        principalTable: "ReceivingBankAccountRevisions",
                        principalColumns: new[] { "ReceivingBankAccountId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TournamentManualPaymentSettings_Tournaments_TournamentId",
                        column: x => x.TournamentId,
                        principalTable: "Tournaments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BankReceiptClaims",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReceivingBankAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ManualPaymentRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NormalizedBankTransactionId = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false, collation: "Latin1_General_100_CI_AS"),
                    CreditedAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "varchar(3)", unicode: false, maxLength: 3, nullable: false),
                    BankPostedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    VerifiedByAdminId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    VerifiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BankReceiptClaims", x => x.Id);
                    table.CheckConstraint("CK_BankReceiptClaims_Amount", "[CreditedAmount] > 0");
                    table.CheckConstraint("CK_BankReceiptClaims_Dates", "[VerifiedAtUtc] >= [BankPostedAt]");
                    table.ForeignKey(
                        name: "FK_BankReceiptClaims_ManualPaymentRequests_ReceivingBankAccountId_ManualPaymentRequestId",
                        columns: x => new { x.ReceivingBankAccountId, x.ManualPaymentRequestId },
                        principalTable: "ManualPaymentRequests",
                        principalColumns: new[] { "ReceivingBankAccountId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BankReceiptClaims_Payments_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "Payments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ManualPaymentDecisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ManualPaymentRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AdministratorId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    PlayerMessage = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    DecidedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ManualPaymentDecisions", x => x.Id);
                    table.CheckConstraint("CK_ManualPaymentDecisions_Decision", "[Kind] BETWEEN 0 AND 4 AND LEN(LTRIM(RTRIM([Reason]))) > 0");
                    table.ForeignKey(
                        name: "FK_ManualPaymentDecisions_ManualPaymentRequests_ManualPaymentRequestId",
                        column: x => x.ManualPaymentRequestId,
                        principalTable: "ManualPaymentRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ManualTransferSubmissions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ManualPaymentRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SenderName = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    SenderBank = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    TransferTime = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReceiptReference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    SubmittedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ManualTransferSubmissions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ManualTransferSubmissions_ManualPaymentRequests_ManualPaymentRequestId",
                        column: x => x.ManualPaymentRequestId,
                        principalTable: "ManualPaymentRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BankReceiptClaims_ManualPaymentRequestId",
                table: "BankReceiptClaims",
                column: "ManualPaymentRequestId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BankReceiptClaims_PaymentId",
                table: "BankReceiptClaims",
                column: "PaymentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BankReceiptClaims_ReceivingBankAccountId_ManualPaymentRequestId",
                table: "BankReceiptClaims",
                columns: new[] { "ReceivingBankAccountId", "ManualPaymentRequestId" });

            migrationBuilder.CreateIndex(
                name: "IX_BankReceiptClaims_ReceivingBankAccountId_NormalizedBankTransactionId",
                table: "BankReceiptClaims",
                columns: new[] { "ReceivingBankAccountId", "NormalizedBankTransactionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ManualPaymentDecisions_ManualPaymentRequestId",
                table: "ManualPaymentDecisions",
                column: "ManualPaymentRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_ManualPaymentRequests_LeagueSeatReservationId",
                table: "ManualPaymentRequests",
                column: "LeagueSeatReservationId",
                unique: true,
                filter: "[LeagueSeatReservationId] IS NOT NULL AND [Status] IN (0, 1, 2)");

            migrationBuilder.CreateIndex(
                name: "IX_ManualPaymentRequests_PlayerId",
                table: "ManualPaymentRequests",
                column: "PlayerId");

            migrationBuilder.CreateIndex(
                name: "IX_ManualPaymentRequests_ReceivingBankAccountId_ReceivingBankAccountRevisionId",
                table: "ManualPaymentRequests",
                columns: new[] { "ReceivingBankAccountId", "ReceivingBankAccountRevisionId" });

            migrationBuilder.CreateIndex(
                name: "IX_ManualPaymentRequests_ReceivingBankAccountId_Status_IssuedAtUtc",
                table: "ManualPaymentRequests",
                columns: new[] { "ReceivingBankAccountId", "Status", "IssuedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ManualPaymentRequests_Reference",
                table: "ManualPaymentRequests",
                column: "Reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ManualPaymentRequests_Status_PaymentDeadlineUtc",
                table: "ManualPaymentRequests",
                columns: new[] { "Status", "PaymentDeadlineUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ManualPaymentRequests_TournamentEntryHoldId",
                table: "ManualPaymentRequests",
                column: "TournamentEntryHoldId",
                unique: true,
                filter: "[TournamentEntryHoldId] IS NOT NULL AND [Status] IN (0, 1, 2)");

            migrationBuilder.CreateIndex(
                name: "IX_ManualPaymentRequests_TournamentId_PlayerId",
                table: "ManualPaymentRequests",
                columns: new[] { "TournamentId", "PlayerId" },
                unique: true,
                filter: "[Status] IN (0, 1, 2)");

            migrationBuilder.CreateIndex(
                name: "IX_ManualPaymentRequests_TournamentId_PlayerId_TournamentEntryHoldId",
                table: "ManualPaymentRequests",
                columns: new[] { "TournamentId", "PlayerId", "TournamentEntryHoldId" });

            migrationBuilder.CreateIndex(
                name: "IX_ManualPaymentRequests_TournamentRegistrationId",
                table: "ManualPaymentRequests",
                column: "TournamentRegistrationId");

            migrationBuilder.CreateIndex(
                name: "IX_ManualTransferSubmissions_ManualPaymentRequestId_SubmittedAtUtc",
                table: "ManualTransferSubmissions",
                columns: new[] { "ManualPaymentRequestId", "SubmittedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ReceivingBankAccountRevisions_ReceivingBankAccountId_BankCode",
                table: "ReceivingBankAccountRevisions",
                columns: new[] { "ReceivingBankAccountId", "BankCode" });

            migrationBuilder.CreateIndex(
                name: "IX_ReceivingBankAccountRevisions_ReceivingBankAccountId_RevisionNumber",
                table: "ReceivingBankAccountRevisions",
                columns: new[] { "ReceivingBankAccountId", "RevisionNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReceivingBankAccounts_BankInstitutionCode_AccountNumberFingerprint",
                table: "ReceivingBankAccounts",
                columns: new[] { "BankInstitutionCode", "AccountNumberFingerprint" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReceivingBankAccountVerifications_ReceivingBankAccountRevisionId",
                table: "ReceivingBankAccountVerifications",
                column: "ReceivingBankAccountRevisionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TournamentEntryHolds_ExpiresAtUtc",
                table: "TournamentEntryHolds",
                column: "ExpiresAtUtc",
                filter: "[ReleasedAtUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_TournamentEntryHolds_PlayerId",
                table: "TournamentEntryHolds",
                column: "PlayerId");

            migrationBuilder.CreateIndex(
                name: "IX_TournamentEntryHolds_TournamentId_PlayerId",
                table: "TournamentEntryHolds",
                columns: new[] { "TournamentId", "PlayerId" },
                unique: true,
                filter: "[ReleasedAtUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_TournamentManualPaymentSettings_ReceivingBankAccountId_ReceivingBankAccountRevisionId",
                table: "TournamentManualPaymentSettings",
                columns: new[] { "ReceivingBankAccountId", "ReceivingBankAccountRevisionId" });

            migrationBuilder.CreateIndex(
                name: "IX_TournamentManualPaymentSettings_TournamentId",
                table: "TournamentManualPaymentSettings",
                column: "TournamentId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BankReceiptClaims");

            migrationBuilder.DropTable(
                name: "ManualPaymentDecisions");

            migrationBuilder.DropTable(
                name: "ManualTransferSubmissions");

            migrationBuilder.DropTable(
                name: "ReceivingBankAccountVerifications");

            migrationBuilder.DropTable(
                name: "TournamentManualPaymentSettings");

            migrationBuilder.DropTable(
                name: "ManualPaymentRequests");

            migrationBuilder.DropTable(
                name: "ReceivingBankAccountRevisions");

            migrationBuilder.DropTable(
                name: "TournamentEntryHolds");

            migrationBuilder.DropTable(
                name: "ReceivingBankAccounts");
        }
    }
}
