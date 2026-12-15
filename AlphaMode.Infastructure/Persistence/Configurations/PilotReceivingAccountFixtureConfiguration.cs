using AlphaMode.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlphaMode.Infrastructure.Persistence.Configurations;

public sealed class PilotReceivingAccountFixtureConfiguration : IEntityTypeConfiguration<PilotReceivingAccountFixture>
{
    public void Configure(EntityTypeBuilder<PilotReceivingAccountFixture> builder)
    {
        builder.ToTable("PilotReceivingAccountFixtures", table =>
        {
            table.HasTrigger("TR_PilotReceivingAccountFixtures_Settlement");
            table.HasCheckConstraint("CK_PilotReceivingAccountFixtures_Provisioning",
                "LEN(LTRIM(RTRIM([ProvisionedByAdminId]))) > 0 AND DATEPART(TZOFFSET, [ProvisionedAtUtc]) = 0");
        });
        builder.HasKey(x => x.ReceivingBankAccountRevisionId);
        builder.HasIndex(x => x.FixtureId).IsUnique();
        builder.HasOne<ReceivingBankAccountRevision>().WithOne()
            .HasForeignKey<PilotReceivingAccountFixture>(x => x.ReceivingBankAccountRevisionId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.ProvisionedByAdminId).HasMaxLength(450);
        foreach (var property in builder.Metadata.GetProperties())
            property.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
    }
}
