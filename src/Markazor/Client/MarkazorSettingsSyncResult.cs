using Markazor.Core.GitHub;
using Markazor.Core.Setup;

namespace Markazor.Client;

public sealed record MarkazorSettingsVersion(MarkazorRepositoryStatus Repository, string? SettingsSha, string? IconSha);

public sealed record MarkazorSettingsSyncResult(
    bool Succeeded,
    string? CommitSha,
    string? Message,
    MarkazorGitHubClientResultKind? Kind = null,
    MarkazorSettingsVersion? Version = null,
    MarkazorSiteSettings? Settings = null);
