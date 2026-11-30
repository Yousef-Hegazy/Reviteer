using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Reviteer.Desktop.Features.DesktopSettings;

/// <summary>Registers per-user desktop settings persistence services.</summary>
public static class DesktopSettingsRegistration
{
    public static IServiceCollection AddDesktopSettings(this IServiceCollection services, string? settingsFilePath = null)
    {
        services.AddSingleton(sp => new DesktopSettingsStore(
            settingsFilePath,
            sp.GetService<ILogger<DesktopSettingsStore>>()));
        services.AddSingleton<IDesktopSettingsStore>(sp => sp.GetRequiredService<DesktopSettingsStore>());
        return services;
    }
}
