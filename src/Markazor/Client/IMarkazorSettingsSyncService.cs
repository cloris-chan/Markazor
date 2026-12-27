using Markazor.Core.Setup;

namespace Markazor.Client;

public interface IMarkazorSettingsSyncService
{
    Task<MarkazorSettingsSyncResult> LoadAsync(
        MarkazorRepositoryStatus target, CancellationToken cancellationToken = default);

    Task<MarkazorSettingsSyncResult> SaveAsync(
        MarkazorSiteSettings settings,
        MarkazorSettingsVersion? expected,
        MarkazorSettingsAsset? siteIcon = null,
        CancellationToken cancellationToken = default);
}
