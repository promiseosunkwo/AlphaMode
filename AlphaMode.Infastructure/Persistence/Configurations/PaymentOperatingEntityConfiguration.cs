using AlphaMode.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlphaMode.Infastructure.Persistence.Configurations;

public sealed class PaymentOperatingEntityConfiguration : IEntityTypeConfiguration<PaymentOperatingEntity>
{
    public void Configure(EntityTypeBuilder<PaymentOperatingEntity> b)
    {
        b.Property(x => x.LegalName).HasMaxLength(200).IsRequired();
        b.Property(x => x.RegistryCode).HasMaxLength(100).IsRequired();
        b.HasIndex(x => x.RegistryCode).IsUnique();
    }
}

public sealed class ReceivingAccountOwnershipVerificationConfiguration : IEntityTypeConfiguration<ReceivingAccountOwnershipVerification>
{
    public void Configure(EntityTypeBuilder<ReceivingAccountOwnershipVerification> b)
    {
        b.ToTable("ReceivingAccountOwnershipVerifications", table =>
        {
            table.HasCheckConstraint("CK_ReceivingAccountOwnershipVerifications_Evidence",
                "LEN([VerifiedByAdminId]) > 0 AND LEN([Method]) > 0 AND LEN([EvidenceReference]) > 0");
            table.HasCheckConstraint("CK_ReceivingAccountOwnershipVerifications_Revocation",
                "([RevokedAtUtc] IS NULL AND [RevokedByAdminId] IS NULL AND [RevocationReason] IS NULL) OR " +
                "([RevokedAtUtc] IS NOT NULL AND [RevokedAtUtc] >= [VerifiedAtUtc] AND [RevokedByAdminId] IS NOT NULL " +
                "AND LEN([RevokedByAdminId]) > 0 AND [RevocationReason] IS NOT NULL AND LEN([RevocationReason]) > 0)");
        });
        b.HasOne<ReceivingBankAccountRevision>().WithMany().HasForeignKey(x => x.ReceivingBankAccountRevisionId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PaymentOperatingEntity>().WithMany().HasForeignKey(x => x.OperatingEntityId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.ReceivingBankAccountRevisionId).IsUnique().HasFilter("[RevokedAtUtc] IS NULL");
        b.HasIndex(x => new { x.ReceivingBankAccountRevisionId, x.VerifiedAtUtc });
        b.Property(x => x.VerifiedByAdminId).HasMaxLength(450).IsRequired();
        b.Property(x => x.RevokedByAdminId).HasMaxLength(450);
        b.Property(x => x.Method).HasMaxLength(300).IsRequired();
        b.Property(x => x.EvidenceReference).HasMaxLength(200).IsRequired();
        b.Property(x => x.RevocationReason).HasMaxLength(500);
        b.Property(x => x.Version).IsRowVersion();
    }
}
