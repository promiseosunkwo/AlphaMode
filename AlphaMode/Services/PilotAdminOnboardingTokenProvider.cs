using AlphaMode.Domain.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace AlphaMode.Services;

public sealed class PilotAdminOnboardingTokenOptions : DataProtectionTokenProviderOptions
{
    public PilotAdminOnboardingTokenOptions()
    {
        Name = PilotAdminOnboardingTokenProvider.ProviderName;
        TokenLifespan = TimeSpan.FromMinutes(10);
    }
}

public sealed class PilotAdminOnboardingTokenProvider(IDataProtectionProvider protection,
    IOptions<PilotAdminOnboardingTokenOptions> options,
    ILogger<DataProtectorTokenProvider<ApplicationUser>> logger)
    : DataProtectorTokenProvider<ApplicationUser>(protection, options, logger)
{
    public const string ProviderName = "DevelopmentPilotAdminOnboarding";
}
