using AlphaMode.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlphaMode.Infastructure.Persistence.Configurations;

public sealed class ManualPaymentReconciliationConfiguration :
    IEntityTypeConfiguration<ManualPaymentReconciliationCase>,
    IEntityTypeConfiguration<ManualPaymentReconciliationEvent>
{
    public void Configure(EntityTypeBuilder<ManualPaymentReconciliationCase> builder)
    {
        builder.ToTable("ManualPaymentReconciliationCases", table =>
        {
            table.HasTrigger("TR_ManualPaymentReconciliationCases_Settlement");
            table.HasCheckConstraint("CK_ManualPaymentReconciliationCases_State",
                "[State] BETWEEN 0 AND 4");
            table.HasCheckConstraint("CK_ManualPaymentReconciliationCases_Reason",
                "LEN(LTRIM(RTRIM([OriginalReason]))) > 0");
            table.HasCheckConstraint("CK_ManualPaymentReconciliationCases_Dates",
                "[CreatedAtUtc] <= [UpdatedAtUtc] AND DATEPART(TZOFFSET, [CreatedAtUtc]) = 0 AND DATEPART(TZOFFSET, [UpdatedAtUtc]) = 0");
        });
        builder.HasOne<BankReceiptClaim>().WithOne()
            .HasForeignKey<ManualPaymentReconciliationCase>(x => x.BankReceiptClaimId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<PaidLeagueTransferTerms>().WithMany().HasForeignKey(x => x.PaidLeagueTransferTermsId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.PaidLeagueTransferTermsId).IsUnique();
        builder.HasIndex(x => x.BankReceiptClaimId).IsUnique();
        builder.HasIndex(x => new { x.State, x.UpdatedAtUtc, x.Id }).IsDescending(false, true, true);
        builder.Property(x => x.BankReceiptClaimId).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        builder.Property(x => x.OriginalReason).HasMaxLength(500).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        builder.Property(x => x.CreatedAtUtc).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        builder.Property(x => x.Version).IsRowVersion();
    }

    public void Configure(EntityTypeBuilder<ManualPaymentReconciliationEvent> builder)
    {
        builder.ToTable("ManualPaymentReconciliationEvents", table =>
        {
            table.HasTrigger("TR_ManualPaymentReconciliationEvents_Settlement");
            table.HasCheckConstraint("CK_ManualPaymentReconciliationEvents_Decision",
                "LEN(LTRIM(RTRIM([AdministratorId]))) > 0 AND LEN(LTRIM(RTRIM([Reason]))) > 0 AND DATEPART(TZOFFSET, [RecordedAtUtc]) = 0");
            table.HasCheckConstraint("CK_ManualPaymentReconciliationEvents_Transition", """
                ([Action] = 0 AND [PreviousState] IS NULL AND [ResultingState] = 0)
                OR ([Action] = 1 AND [PreviousState] IS NOT NULL AND [PreviousState] = 0 AND [ResultingState] = 1)
                OR ([Action] = 2 AND [PreviousState] IS NOT NULL AND [PreviousState] IN (1, 2) AND [ResultingState] IN (2, 3))
                OR ([Action] = 3 AND [PreviousState] IS NOT NULL AND [PreviousState] IN (0, 1) AND [ResultingState] = 4)
                """);
            table.HasCheckConstraint("CK_ManualPaymentReconciliationEvents_Refund", """
                ([Action] = 2
                    AND [RefundAmount] IS NOT NULL AND [RefundAmount] > 0
                    AND [RefundCurrency] IS NOT NULL AND DATALENGTH([RefundCurrency]) = 3
                    AND [RefundCurrency] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^A-Z]%'
                    AND [RefundBankPostedAtUtc] IS NOT NULL AND [RefundBankPostedAtUtc] <= [RecordedAtUtc]
                    AND DATEPART(TZOFFSET, [RefundBankPostedAtUtc]) = 0
                    AND [NormalizedRefundTransactionReference] IS NOT NULL
                    AND LEN(LTRIM(RTRIM([NormalizedRefundTransactionReference]))) > 0
                    AND DATALENGTH([NormalizedRefundTransactionReference]) = DATALENGTH(LTRIM(RTRIM([NormalizedRefundTransactionReference])))
                    AND [NormalizedRefundTransactionReference] COLLATE Latin1_General_100_BIN2 =
                        UPPER([NormalizedRefundTransactionReference]) COLLATE Latin1_General_100_BIN2
                    AND [DebitBankInstitutionCode] IS NOT NULL AND DATALENGTH([DebitBankInstitutionCode]) = 6
                    AND [DebitBankInstitutionCode] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9]%'
                    AND [DebitAccountNumberFingerprint] IS NOT NULL AND DATALENGTH([DebitAccountNumberFingerprint]) = 64
                    AND [DebitAccountNumberFingerprint] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9A-F]%')
                OR ([Action] <> 2 AND [RefundAmount] IS NULL AND [RefundCurrency] IS NULL
                    AND [RefundBankPostedAtUtc] IS NULL AND [NormalizedRefundTransactionReference] IS NULL
                    AND [DebitBankInstitutionCode] IS NULL AND [DebitAccountNumberFingerprint] IS NULL)
                """);
        });
        builder.HasOne<ManualPaymentReconciliationCase>().WithMany()
            .HasForeignKey(x => x.ReconciliationCaseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ReconciliationCaseId, x.RecordedAtUtc, x.Id }).IsDescending(false, true, true);
        builder.HasIndex(x => new { x.DebitBankInstitutionCode, x.DebitAccountNumberFingerprint, x.NormalizedRefundTransactionReference })
            .HasDatabaseName("UX_ManualPaymentReconciliationEvents_DebitRefund")
            .IsUnique().HasFilter("[Action] = 2");
        builder.Property(x => x.AdministratorId).HasMaxLength(450);
        builder.Property(x => x.Reason).HasMaxLength(500);
        builder.Property(x => x.RefundAmount).HasPrecision(18, 2);
        builder.Property(x => x.RefundCurrency).IsUnicode(false).HasMaxLength(3);
        builder.Property(x => x.DebitBankInstitutionCode).IsUnicode(false).HasMaxLength(6);
        builder.Property(x => x.DebitAccountNumberFingerprint).IsUnicode(false).HasMaxLength(64);
        builder.Property(x => x.NormalizedRefundTransactionReference).HasMaxLength(150).UseCollation("Latin1_General_100_CI_AS");
        foreach (var property in builder.Metadata.GetProperties())
            property.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
    }
}
