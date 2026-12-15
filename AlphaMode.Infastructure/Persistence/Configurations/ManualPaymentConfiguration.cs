using AlphaMode.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlphaMode.Infastructure.Persistence.Configurations;

public sealed class ManualPaymentConfiguration :
    IEntityTypeConfiguration<ReceivingBankAccount>,
    IEntityTypeConfiguration<ReceivingBankAccountRevision>,
    IEntityTypeConfiguration<ReceivingBankAccountVerification>,
    IEntityTypeConfiguration<TournamentManualPaymentSettings>,
    IEntityTypeConfiguration<TournamentEntryHold>,
    IEntityTypeConfiguration<ManualPaymentRequest>,
    IEntityTypeConfiguration<ManualTransferSubmission>,
    IEntityTypeConfiguration<ManualPaymentDecision>,
    IEntityTypeConfiguration<BankReceiptClaim>
{
    public void Configure(EntityTypeBuilder<ReceivingBankAccount> b)
    {
        b.ToTable("ReceivingBankAccounts", table =>
        {
            table.HasCheckConstraint("CK_ReceivingBankAccounts_InstitutionCode",
                "DATALENGTH([BankInstitutionCode]) = 6 AND [BankInstitutionCode] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9]%'");
            table.HasCheckConstraint("CK_ReceivingBankAccounts_State",
                "[Status] BETWEEN 0 AND 2 AND [CurrentRevision] > 0");
        });
        b.Property(x => x.Nickname).HasMaxLength(80);
        b.Property(x => x.AccountNumberFingerprint).HasMaxLength(64).IsUnicode(false);
        b.Property(x => x.BankInstitutionCode).HasMaxLength(6).IsUnicode(false);
        b.HasAlternateKey(x => new { x.Id, x.BankInstitutionCode });
        b.HasIndex(x => new { x.BankInstitutionCode, x.AccountNumberFingerprint }).IsUnique();
        b.Property(x => x.Version).IsRowVersion();
    }

    public void Configure(EntityTypeBuilder<ReceivingBankAccountRevision> b)
    {
        b.ToTable("ReceivingBankAccountRevisions", table =>
        {
            table.HasTrigger("TR_ReceivingBankAccountRevisions_PilotFixture");
            table.HasCheckConstraint("CK_ReceivingBankAccountRevisions_Revision",
                "[RevisionNumber] > 0");
        });
        b.HasAlternateKey(x => new { x.ReceivingBankAccountId, x.Id });
        b.HasIndex(x => new { x.ReceivingBankAccountId, x.RevisionNumber }).IsUnique();
        b.HasOne<ReceivingBankAccount>().WithMany().HasForeignKey(x => new { x.ReceivingBankAccountId, x.BankCode })
            .HasPrincipalKey(x => new { x.Id, x.BankInstitutionCode }).OnDelete(DeleteBehavior.Restrict);
        BankFields(b);
        b.Property(x => x.BankCode).HasMaxLength(6).IsUnicode(false).IsRequired();
        b.Property(x => x.CreatedByAdminId).HasMaxLength(450);
        Immutable(b);
    }

    public void Configure(EntityTypeBuilder<ReceivingBankAccountVerification> b)
    {
        b.ToTable("ReceivingBankAccountVerifications");
        b.HasOne<ReceivingBankAccountRevision>().WithMany().HasForeignKey(x => x.ReceivingBankAccountRevisionId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.ReceivingBankAccountRevisionId).IsUnique();
        b.Property(x => x.VerifiedByAdminId).HasMaxLength(450);
        b.Property(x => x.Method).HasMaxLength(300);
        b.Property(x => x.EvidenceReference).HasMaxLength(200);
        Immutable(b);
    }

    public void Configure(EntityTypeBuilder<TournamentManualPaymentSettings> b)
    {
        b.ToTable("TournamentManualPaymentSettings", table =>
        {
            table.HasCheckConstraint("CK_TournamentManualPaymentSettings_Windows",
                "[PaymentWindowHours] > 0 AND [VerificationGraceHours] >= 0");
        });
        b.HasOne<Tournament>().WithMany().HasForeignKey(x => x.TournamentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ReceivingBankAccountRevision>().WithMany()
            .HasForeignKey(x => new { x.ReceivingBankAccountId, Id = x.ReceivingBankAccountRevisionId })
            .HasPrincipalKey(x => new { x.ReceivingBankAccountId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.TournamentId).IsUnique();
        b.Property(x => x.Currency).HasMaxLength(3).IsUnicode(false);
        b.Property(x => x.Instructions).HasMaxLength(1000);
        b.Property(x => x.Version).IsRowVersion();
    }

    public void Configure(EntityTypeBuilder<TournamentEntryHold> b)
    {
        b.ToTable("TournamentEntryHolds", table =>
        {
            table.HasCheckConstraint("CK_TournamentEntryHolds_Dates",
                "[ExpiresAtUtc] > [HeldAtUtc] AND ([ReleasedAtUtc] IS NULL OR [ReleasedAtUtc] >= [HeldAtUtc])");
        });
        b.HasAlternateKey(x => new { x.TournamentId, x.PlayerId, x.Id });
        b.HasOne<Tournament>().WithMany().HasForeignKey(x => x.TournamentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Player>().WithMany().HasForeignKey(x => x.PlayerId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.TournamentId, x.PlayerId }).IsUnique().HasFilter("[ReleasedAtUtc] IS NULL");
        b.HasIndex(x => x.ExpiresAtUtc).HasFilter("[ReleasedAtUtc] IS NULL");
        b.Property(x => x.Version).IsRowVersion();
    }

    public void Configure(EntityTypeBuilder<ManualPaymentRequest> b)
    {
        b.ToTable("ManualPaymentRequests", table =>
        {
            table.HasTrigger("TR_ManualPaymentRequests_Settlement");
            table.HasCheckConstraint("CK_ManualPaymentRequests_SettlementIntent", "[SettlementIntent] IN (0, 1)");
            table.HasCheckConstraint("CK_ManualPaymentRequests_Hold",
                "([TournamentEntryHoldId] IS NULL AND [LeagueSeatReservationId] IS NOT NULL) OR ([TournamentEntryHoldId] IS NOT NULL AND [LeagueSeatReservationId] IS NULL)");
            table.HasCheckConstraint("CK_ManualPaymentRequests_Dates",
                "[PaymentDeadlineUtc] > [IssuedAtUtc] AND ([VerificationHoldUntilUtc] IS NULL OR [VerificationHoldUntilUtc] >= [PaymentDeadlineUtc])");
            table.HasCheckConstraint("CK_ManualPaymentRequests_Amount",
                "[ExpectedAmount] > 0");
            table.HasCheckConstraint("CK_ManualPaymentRequests_State",
                "[Status] BETWEEN 0 AND 6 AND [FulfilmentStatus] BETWEEN 0 AND 3 AND ([FulfilmentStatus] NOT IN (1, 2) OR [Status] = 3) AND ([FulfilmentStatus] <> 1 OR [TournamentRegistrationId] IS NOT NULL)");
        });
        b.HasAlternateKey(x => new { x.ReceivingBankAccountId, x.Id });
        b.HasOne<Tournament>().WithMany().HasForeignKey(x => x.TournamentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Player>().WithMany().HasForeignKey(x => x.PlayerId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ReceivingBankAccountRevision>().WithMany()
            .HasForeignKey(x => new { x.ReceivingBankAccountId, Id = x.ReceivingBankAccountRevisionId })
            .HasPrincipalKey(x => new { x.ReceivingBankAccountId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TournamentEntryHold>().WithMany()
            .HasForeignKey(x => new { x.TournamentId, x.PlayerId, Id = x.TournamentEntryHoldId })
            .HasPrincipalKey(x => new { x.TournamentId, x.PlayerId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<LeagueSeatReservation>().WithMany().HasForeignKey(x => x.LeagueSeatReservationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TournamentRegistration>().WithMany().HasForeignKey(x => x.TournamentRegistrationId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.Reference).IsUnique();
        b.HasIndex(x => new { x.TournamentId, x.PlayerId }).IsUnique().HasFilter("[Status] IN (0, 1, 2)");
        b.HasIndex(x => x.TournamentEntryHoldId).IsUnique().HasFilter("[TournamentEntryHoldId] IS NOT NULL AND [Status] IN (0, 1, 2)");
        b.HasIndex(x => x.LeagueSeatReservationId).IsUnique().HasFilter("[LeagueSeatReservationId] IS NOT NULL AND [Status] IN (0, 1, 2)");
        b.HasIndex(x => new { x.Status, x.PaymentDeadlineUtc });
        b.HasIndex(x => new { x.ReceivingBankAccountId, x.Status, x.IssuedAtUtc });
        BankFields(b);
        b.Property(x => x.ExpectedAmount).HasPrecision(18, 2);
        b.Property(x => x.Reference).HasMaxLength(20).IsUnicode(false).UseCollation("Latin1_General_100_CI_AS");
        b.Property(x => x.Instructions).HasMaxLength(1000);
        b.Property(x => x.Version).IsRowVersion();
        Immutable(b, nameof(ManualPaymentRequest.Status), nameof(ManualPaymentRequest.FulfilmentStatus),
            nameof(ManualPaymentRequest.TournamentRegistrationId), nameof(ManualPaymentRequest.VerificationHoldUntilUtc));
    }

    public void Configure(EntityTypeBuilder<ManualTransferSubmission> b)
    {
        b.ToTable("ManualTransferSubmissions");
        b.HasOne<ManualPaymentRequest>().WithMany().HasForeignKey(x => x.ManualPaymentRequestId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.ManualPaymentRequestId, x.SubmittedAtUtc });
        b.Property(x => x.SenderName).HasMaxLength(150);
        b.Property(x => x.SenderBank).HasMaxLength(120);
        b.Property(x => x.ReceiptReference).HasMaxLength(200);
        Immutable(b);
    }

    public void Configure(EntityTypeBuilder<ManualPaymentDecision> b)
    {
        b.ToTable("ManualPaymentDecisions", table =>
        {
            table.HasCheckConstraint("CK_ManualPaymentDecisions_Decision",
                "[Kind] BETWEEN 0 AND 4 AND LEN(LTRIM(RTRIM([Reason]))) > 0");
        });
        b.HasOne<ManualPaymentRequest>().WithMany().HasForeignKey(x => x.ManualPaymentRequestId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.AdministratorId).HasMaxLength(450);
        b.Property(x => x.Reason).HasMaxLength(500);
        b.Property(x => x.PlayerMessage).HasMaxLength(500);
        Immutable(b);
    }

    public void Configure(EntityTypeBuilder<BankReceiptClaim> b)
    {
        b.ToTable("BankReceiptClaims", table =>
        {
            table.HasTrigger("TR_BankReceiptClaims_Settlement");
            table.HasCheckConstraint("CK_BankReceiptClaims_SettlementProvenance", "[SettlementProvenance] IN (0, 1, 2)");
            table.HasCheckConstraint("CK_BankReceiptClaims_Amount",
                "[CreditedAmount] > 0");
            table.HasCheckConstraint("CK_BankReceiptClaims_Dates",
                "[VerifiedAtUtc] >= [BankPostedAt]");
        });
        b.HasOne<ManualPaymentRequest>().WithMany()
            .HasForeignKey(x => new { x.ReceivingBankAccountId, Id = x.ManualPaymentRequestId })
            .HasPrincipalKey(x => new { x.ReceivingBankAccountId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Payment>().WithMany().HasForeignKey(x => x.PaymentId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.ReceivingBankAccountId, x.NormalizedBankTransactionId }).IsUnique();
        b.HasIndex(x => x.ManualPaymentRequestId).IsUnique();
        b.HasIndex(x => x.PaymentId).IsUnique();
        b.Property(x => x.NormalizedBankTransactionId).HasMaxLength(150).UseCollation("Latin1_General_100_CI_AS");
        b.Property(x => x.CreditedAmount).HasPrecision(18, 2);
        b.Property(x => x.Currency).HasMaxLength(3).IsUnicode(false);
        b.Property(x => x.VerifiedByAdminId).HasMaxLength(450);
        Immutable(b);
    }

    private static void BankFields<T>(EntityTypeBuilder<T> b) where T : class
    {
        b.Property<string>("BankName").HasMaxLength(120);
        b.Property<string>("BankCode").HasMaxLength(30);
        b.Property<string>("AccountNumber").HasMaxLength(34).IsUnicode(false);
        b.Property<string>("AccountHolder").HasMaxLength(150);
        b.Property<string>("Currency").HasMaxLength(3).IsUnicode(false);
    }

    private static void Immutable<T>(EntityTypeBuilder<T> b, params string[] mutable) where T : class
    {
        foreach (var property in b.Metadata.GetProperties())
            if (!mutable.Contains(property.Name))
                property.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
    }
}
