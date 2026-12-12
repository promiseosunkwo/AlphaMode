using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaMode.Infastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddManualPaymentReconciliation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ManualPaymentReconciliationCases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BankReceiptClaimId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    OriginalReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ManualPaymentReconciliationCases", x => x.Id);
                    table.CheckConstraint("CK_ManualPaymentReconciliationCases_Dates", "[CreatedAtUtc] <= [UpdatedAtUtc] AND DATEPART(TZOFFSET, [CreatedAtUtc]) = 0 AND DATEPART(TZOFFSET, [UpdatedAtUtc]) = 0");
                    table.CheckConstraint("CK_ManualPaymentReconciliationCases_Reason", "LEN(LTRIM(RTRIM([OriginalReason]))) > 0");
                    table.CheckConstraint("CK_ManualPaymentReconciliationCases_State", "[State] BETWEEN 0 AND 4");
                    table.ForeignKey(
                        name: "FK_ManualPaymentReconciliationCases_BankReceiptClaims_BankReceiptClaimId",
                        column: x => x.BankReceiptClaimId,
                        principalTable: "BankReceiptClaims",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ManualPaymentReconciliationEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReconciliationCaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AdministratorId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Action = table.Column<int>(type: "int", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    RecordedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    PreviousState = table.Column<int>(type: "int", nullable: true),
                    ResultingState = table.Column<int>(type: "int", nullable: false),
                    RefundAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    RefundCurrency = table.Column<string>(type: "varchar(3)", unicode: false, maxLength: 3, nullable: true),
                    RefundBankPostedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    NormalizedRefundTransactionReference = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true, collation: "Latin1_General_100_CI_AS"),
                    DebitBankInstitutionCode = table.Column<string>(type: "varchar(6)", unicode: false, maxLength: 6, nullable: true),
                    DebitAccountNumberFingerprint = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ManualPaymentReconciliationEvents", x => x.Id);
                    table.CheckConstraint("CK_ManualPaymentReconciliationEvents_Decision", "LEN(LTRIM(RTRIM([AdministratorId]))) > 0 AND LEN(LTRIM(RTRIM([Reason]))) > 0 AND DATEPART(TZOFFSET, [RecordedAtUtc]) = 0");
                    table.CheckConstraint("CK_ManualPaymentReconciliationEvents_Refund", "([Action] = 2\n    AND [RefundAmount] IS NOT NULL AND [RefundAmount] > 0\n    AND [RefundCurrency] IS NOT NULL AND DATALENGTH([RefundCurrency]) = 3\n    AND [RefundCurrency] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^A-Z]%'\n    AND [RefundBankPostedAtUtc] IS NOT NULL AND [RefundBankPostedAtUtc] <= [RecordedAtUtc]\n    AND DATEPART(TZOFFSET, [RefundBankPostedAtUtc]) = 0\n    AND [NormalizedRefundTransactionReference] IS NOT NULL\n    AND LEN(LTRIM(RTRIM([NormalizedRefundTransactionReference]))) > 0\n    AND DATALENGTH([NormalizedRefundTransactionReference]) = DATALENGTH(LTRIM(RTRIM([NormalizedRefundTransactionReference])))\n    AND [NormalizedRefundTransactionReference] COLLATE Latin1_General_100_BIN2 =\n        UPPER([NormalizedRefundTransactionReference]) COLLATE Latin1_General_100_BIN2\n    AND [DebitBankInstitutionCode] IS NOT NULL AND DATALENGTH([DebitBankInstitutionCode]) = 6\n    AND [DebitBankInstitutionCode] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9]%'\n    AND [DebitAccountNumberFingerprint] IS NOT NULL AND DATALENGTH([DebitAccountNumberFingerprint]) = 64\n    AND [DebitAccountNumberFingerprint] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9A-F]%')\nOR ([Action] <> 2 AND [RefundAmount] IS NULL AND [RefundCurrency] IS NULL\n    AND [RefundBankPostedAtUtc] IS NULL AND [NormalizedRefundTransactionReference] IS NULL\n    AND [DebitBankInstitutionCode] IS NULL AND [DebitAccountNumberFingerprint] IS NULL)");
                    table.CheckConstraint("CK_ManualPaymentReconciliationEvents_Transition", "([Action] = 0 AND [PreviousState] IS NULL AND [ResultingState] = 0)\nOR ([Action] = 1 AND [PreviousState] IS NOT NULL AND [PreviousState] = 0 AND [ResultingState] = 1)\nOR ([Action] = 2 AND [PreviousState] IS NOT NULL AND [PreviousState] IN (1, 2) AND [ResultingState] IN (2, 3))\nOR ([Action] = 3 AND [PreviousState] IS NOT NULL AND [PreviousState] IN (0, 1) AND [ResultingState] = 4)");
                    table.ForeignKey(
                        name: "FK_ManualPaymentReconciliationEvents_ManualPaymentReconciliationCases_ReconciliationCaseId",
                        column: x => x.ReconciliationCaseId,
                        principalTable: "ManualPaymentReconciliationCases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ManualPaymentReconciliationCases_BankReceiptClaimId",
                table: "ManualPaymentReconciliationCases",
                column: "BankReceiptClaimId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ManualPaymentReconciliationCases_State_UpdatedAtUtc_Id",
                table: "ManualPaymentReconciliationCases",
                columns: new[] { "State", "UpdatedAtUtc", "Id" },
                descending: new[] { false, true, true });

            migrationBuilder.CreateIndex(
                name: "IX_ManualPaymentReconciliationEvents_ReconciliationCaseId_RecordedAtUtc_Id",
                table: "ManualPaymentReconciliationEvents",
                columns: new[] { "ReconciliationCaseId", "RecordedAtUtc", "Id" },
                descending: new[] { false, true, true });

            migrationBuilder.CreateIndex(
                name: "UX_ManualPaymentReconciliationEvents_DebitRefund",
                table: "ManualPaymentReconciliationEvents",
                columns: new[] { "DebitBankInstitutionCode", "DebitAccountNumberFingerprint", "NormalizedRefundTransactionReference" },
                unique: true,
                filter: "[Action] = 2");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ManualPaymentReconciliationEvents");

            migrationBuilder.DropTable(
                name: "ManualPaymentReconciliationCases");
        }
    }
}
