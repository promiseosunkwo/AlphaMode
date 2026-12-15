using AlphaMode.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlphaMode.Infastructure.Persistence.Configurations;

public sealed class PaidLeagueTransferTermsConfiguration : IEntityTypeConfiguration<PaidLeagueTransferTerms>
{
    public void Configure(EntityTypeBuilder<PaidLeagueTransferTerms> builder)
    {
        builder.ToTable("PaidLeagueTransferTerms", table =>
        {
            table.HasTrigger("TR_PaidLeagueTransferTerms_Settlement");
            table.HasCheckConstraint("CK_PaidLeagueTransferTerms_Amounts",
                "[OriginalCredit] > 0 AND [DestinationFee] >= 0 AND [CreditAllocation] >= 0 AND [TopUp] >= 0 AND " +
                "[RefundObligation] >= 0 AND ([TopUp] = 0 OR [RefundObligation] = 0) AND " +
                "[OriginalCredit] = [CreditAllocation] + [RefundObligation] AND [DestinationFee] = [CreditAllocation] + [TopUp]");
            table.HasCheckConstraint("CK_PaidLeagueTransferTerms_State",
                "[Revision] > 0 AND LEN([ApprovedBy]) > 0 AND LEN([Reason]) > 0 AND " +
                "(([DestinationFee] = 0 AND [DestinationAccountRevisionId] IS NULL) OR ([DestinationFee] > 0 AND [DestinationAccountRevisionId] IS NOT NULL)) AND " +
                "([ConsentedAtUtc] IS NULL OR [ConsentedAtUtc] >= [ApprovedAtUtc]) AND " +
                "([TopUpRequestId] IS NULL OR ([TopUp] > 0 AND [ConsentedAtUtc] IS NOT NULL)) AND " +
                "(([CommittedAtUtc] IS NULL AND [DestinationRegistrationId] IS NULL) OR " +
                "([CommittedAtUtc] IS NOT NULL AND [DestinationRegistrationId] IS NOT NULL AND [ConsentedAtUtc] IS NOT NULL AND [CommittedAtUtc] >= [ConsentedAtUtc]))");
        });
        builder.HasOne<TournamentInvitation>().WithMany().HasForeignKey(x => x.InvitationId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<BankReceiptClaim>().WithMany().HasForeignKey(x => x.OriginalReceiptId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<PaymentOperatingEntity>().WithMany().HasForeignKey(x => x.OperatingEntityId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ReceivingBankAccountRevision>().WithMany().HasForeignKey(x => x.DestinationAccountRevisionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ManualPaymentRequest>().WithMany().HasForeignKey(x => x.TopUpRequestId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<TournamentRegistration>().WithMany().HasForeignKey(x => x.DestinationRegistrationId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.InvitationId, x.Revision }).IsUnique();
        builder.HasIndex(x => x.OriginalReceiptId).IsUnique().HasFilter("[CommittedAtUtc] IS NOT NULL");
        builder.HasIndex(x => x.InvitationId).IsUnique().HasFilter("[CommittedAtUtc] IS NOT NULL");
        builder.HasIndex(x => x.TopUpRequestId).IsUnique().HasFilter("[TopUpRequestId] IS NOT NULL");
        builder.Property(x => x.OriginalCredit).HasPrecision(18, 2);
        builder.Property(x => x.DestinationFee).HasPrecision(18, 2);
        builder.Property(x => x.CreditAllocation).HasPrecision(18, 2);
        builder.Property(x => x.TopUp).HasPrecision(18, 2);
        builder.Property(x => x.RefundObligation).HasPrecision(18, 2);
        builder.Property(x => x.ApprovedBy).HasMaxLength(450);
        builder.Property(x => x.Reason).HasMaxLength(500);
        builder.Property(x => x.Version).IsRowVersion();
    }
}
