using Microsoft.EntityFrameworkCore.Migrations;

namespace AlphaMode.Infastructure.Migrations;

public partial class AddSettlementProvenance
{
    private const string OutsidePilot = """
        DB_NAME() COLLATE Latin1_General_100_BIN2 <> N'AlphaModePilotDb'
        OR CONVERT(nvarchar(128), SERVERPROPERTY('ServerName')) COLLATE Latin1_General_100_BIN2 <> N'DESKTOP-A8BADGT\MSSQLSERVER02'
        """;

    private static void InstallGuards(MigrationBuilder migration)
    {
        // Dynamic SQL keeps CREATE TRIGGER first in its batch, including in idempotent EF scripts.
        void Install(string sql) => migration.Sql("EXEC(N'" + sql.Replace("'", "''") + "');");

        Install($$"""
            CREATE TRIGGER dbo.TR_PilotReceivingAccountFixtures_Settlement ON dbo.PilotReceivingAccountFixtures
            AFTER INSERT, UPDATE, DELETE AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM deleted)
                    THROW 51041, 'Pilot fixture identity is immutable.', 1;
                IF EXISTS (SELECT 1 FROM inserted) AND ({{OutsidePilot}})
                    THROW 51042, 'Synthetic accounting is restricted to the approved pilot catalog.', 1;
                IF EXISTS (
                    SELECT 1 FROM inserted i JOIN dbo.ReceivingBankAccountRevisions r ON r.Id = i.ReceivingBankAccountRevisionId
                    WHERE r.BankCode <> '000000' OR r.BankName <> N'AlphaMode Pilot Fixture'
                       OR r.AccountHolder <> N'AlphaMode Pilot Fixture Entity' OR r.Currency <> 'NGN'
                       OR r.AccountNumber COLLATE Latin1_General_100_BIN2 <>
                          'SIM:' + UPPER(LEFT(REPLACE(CONVERT(varchar(36), i.FixtureId),'-',''),30))
                       OR r.CreatedByAdminId <> i.ProvisionedByAdminId OR r.CreatedAtUtc <> i.ProvisionedAtUtc
                       OR EXISTS (SELECT 1 FROM dbo.ManualPaymentRequests q WHERE q.ReceivingBankAccountRevisionId = r.Id)
                       OR EXISTS (SELECT 1 FROM dbo.ReceivingBankAccountVerifications v WHERE v.ReceivingBankAccountRevisionId = r.Id))
                    THROW 51043, 'Only an unused, explicitly synthetic receiving revision can become a pilot fixture.', 1;
            END
            """);

        Install("""
            CREATE TRIGGER dbo.TR_ReceivingBankAccountRevisions_PilotFixture ON dbo.ReceivingBankAccountRevisions
            AFTER UPDATE AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM deleted d JOIN dbo.PilotReceivingAccountFixtures f ON f.ReceivingBankAccountRevisionId = d.Id)
                    THROW 51044, 'Synthetic receiving revisions are immutable.', 1;
            END
            """);

        Install($$"""
            CREATE TRIGGER dbo.TR_ManualPaymentRequests_Settlement ON dbo.ManualPaymentRequests
            AFTER INSERT, UPDATE AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.Id = d.Id
                    WHERE i.Id IS NULL OR d.SettlementIntent <> i.SettlementIntent
                        OR d.ReceivingBankAccountRevisionId <> i.ReceivingBankAccountRevisionId
                        OR d.ReceivingBankAccountId <> i.ReceivingBankAccountId)
                    THROW 51045, 'The settlement intent and receiving revision are immutable.', 1;
                IF EXISTS (SELECT 1 FROM inserted WHERE SettlementIntent = 1) AND ({{OutsidePilot}})
                    THROW 51042, 'Synthetic accounting is restricted to the approved pilot catalog.', 1;
                IF EXISTS (SELECT 1 FROM inserted i
                    LEFT JOIN dbo.PilotReceivingAccountFixtures f ON f.ReceivingBankAccountRevisionId = i.ReceivingBankAccountRevisionId
                    WHERE (i.SettlementIntent = 1 AND f.FixtureId IS NULL)
                        OR (i.SettlementIntent = 0 AND f.FixtureId IS NOT NULL))
                    THROW 51046, 'The receiving fixture must match request settlement intent.', 1;
            END
            """);

        Install($$"""
            CREATE TRIGGER dbo.TR_BankReceiptClaims_Settlement ON dbo.BankReceiptClaims
            AFTER INSERT, UPDATE, DELETE AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM deleted)
                    THROW 51047, 'Receipt evidence and provenance are immutable.', 1;
                IF EXISTS (SELECT 1 FROM inserted WHERE SettlementProvenance = 2) AND ({{OutsidePilot}})
                    THROW 51042, 'Synthetic accounting is restricted to the approved pilot catalog.', 1;
                IF EXISTS (SELECT 1 FROM inserted i JOIN dbo.ManualPaymentRequests r ON r.Id = i.ManualPaymentRequestId
                    LEFT JOIN dbo.PilotReceivingAccountFixtures f ON f.ReceivingBankAccountRevisionId = r.ReceivingBankAccountRevisionId
                    WHERE (i.SettlementProvenance = 2 AND (r.SettlementIntent <> 1 OR f.FixtureId IS NULL
                        OR i.NormalizedBankTransactionId NOT LIKE 'SIM:%'))
                    OR (i.SettlementProvenance <> 2 AND (r.SettlementIntent <> 0 OR f.FixtureId IS NOT NULL
                        OR i.NormalizedBankTransactionId LIKE 'SIM:%')))
                    THROW 51048, 'Receipt evidence is incompatible with the payment request.', 1;
            END
            """);

        Install($$"""
            CREATE TRIGGER dbo.TR_PaidLeagueTransferTerms_Settlement ON dbo.PaidLeagueTransferTerms
            AFTER INSERT, UPDATE AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.Id = d.Id
                    WHERE i.Id IS NULL OR i.OriginalReceiptId <> d.OriginalReceiptId
                       OR (d.TopUpRequestId IS NOT NULL AND (i.TopUpRequestId IS NULL OR i.TopUpRequestId <> d.TopUpRequestId)))
                    THROW 51049, 'Transfer settlement links are immutable once assigned.', 1;
                IF EXISTS (SELECT 1 FROM inserted i JOIN dbo.BankReceiptClaims c ON c.Id = i.OriginalReceiptId
                    WHERE c.SettlementProvenance = 2) AND ({{OutsidePilot}})
                    THROW 51042, 'Synthetic accounting is restricted to the approved pilot catalog.', 1;
                IF EXISTS (SELECT 1 FROM inserted i JOIN dbo.BankReceiptClaims c ON c.Id = i.OriginalReceiptId
                    LEFT JOIN dbo.ManualPaymentRequests r ON r.Id = i.TopUpRequestId
                    LEFT JOIN dbo.PilotReceivingAccountFixtures f ON f.ReceivingBankAccountRevisionId = i.DestinationAccountRevisionId
                    LEFT JOIN dbo.BankReceiptClaims topup ON topup.ManualPaymentRequestId = r.Id
                    WHERE c.SettlementProvenance = 0
                        OR (i.DestinationAccountRevisionId IS NOT NULL AND
                            ((c.SettlementProvenance = 2 AND f.FixtureId IS NULL) OR
                             (c.SettlementProvenance = 1 AND f.FixtureId IS NOT NULL)))
                        OR (r.Id IS NOT NULL AND r.SettlementIntent <> CASE WHEN c.SettlementProvenance = 2 THEN 1 ELSE 0 END)
                        OR (i.TopUp > 0 AND i.CommittedAtUtc IS NOT NULL AND
                            (topup.Id IS NULL OR c.SettlementProvenance <> topup.SettlementProvenance)))
                    THROW 51050, 'Transfer credit and top-up must share established settlement provenance.', 1;
            END
            """);

        Install($$"""
            CREATE TRIGGER dbo.TR_ManualPaymentReconciliationCases_Settlement ON dbo.ManualPaymentReconciliationCases
            AFTER INSERT, UPDATE AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.Id = d.Id
                    WHERE i.Id IS NULL OR i.BankReceiptClaimId <> d.BankReceiptClaimId
                       OR EXISTS (SELECT i.PaidLeagueTransferTermsId EXCEPT SELECT d.PaidLeagueTransferTermsId))
                    THROW 51051, 'Reconciliation settlement links are immutable.', 1;
                IF EXISTS (SELECT 1 FROM inserted i JOIN dbo.BankReceiptClaims c ON c.Id = i.BankReceiptClaimId
                    WHERE c.SettlementProvenance = 2) AND ({{OutsidePilot}})
                    THROW 51042, 'Synthetic accounting is restricted to the approved pilot catalog.', 1;
                IF EXISTS (SELECT 1 FROM inserted i JOIN dbo.PaidLeagueTransferTerms t ON t.Id = i.PaidLeagueTransferTermsId
                    WHERE i.BankReceiptClaimId <> t.OriginalReceiptId OR t.CommittedAtUtc IS NULL OR t.RefundObligation <= 0)
                    THROW 51052, 'The refund case does not match the committed transfer and receipt.', 1;
            END
            """);

        Install($$"""
            CREATE TRIGGER dbo.TR_ManualPaymentReconciliationEvents_Settlement ON dbo.ManualPaymentReconciliationEvents
            AFTER INSERT, UPDATE, DELETE AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM deleted)
                    THROW 51053, 'Refund and reconciliation evidence is append-only.', 1;
                IF EXISTS (SELECT 1 FROM inserted i JOIN dbo.ManualPaymentReconciliationCases s ON s.Id = i.ReconciliationCaseId
                    JOIN dbo.BankReceiptClaims c ON c.Id = s.BankReceiptClaimId
                    WHERE i.Action = 2 AND c.SettlementProvenance = 2) AND ({{OutsidePilot}})
                    THROW 51042, 'Synthetic accounting is restricted to the approved pilot catalog.', 1;
                IF EXISTS (SELECT 1 FROM inserted i JOIN dbo.ManualPaymentReconciliationCases s ON s.Id = i.ReconciliationCaseId
                    JOIN dbo.BankReceiptClaims c ON c.Id = s.BankReceiptClaimId
                    WHERE i.Action = 2 AND ((c.SettlementProvenance = 2 AND
                        (i.NormalizedRefundTransactionReference NOT LIKE 'SIM:%' OR i.DebitBankInstitutionCode <> '000000'))
                        OR (c.SettlementProvenance <> 2 AND
                        (i.NormalizedRefundTransactionReference LIKE 'SIM:%' OR i.DebitBankInstitutionCode = '000000'))))
                    THROW 51054, 'Refund evidence must match receipt provenance.', 1;
            END
            """);
    }
}

