using System.Text.Json;
using Markazor.Core.GitHub;
using Markazor.Core.Security;
using Markazor.Core.Setup;

namespace Markazor.Client;

public sealed class MarkazorSettingsSyncService(
    IMarkazorClientSession session) : IMarkazorSettingsSyncService
{
    private const string SettingsPath = MarkazorRepositoryPaths.SettingsPath;

    public async Task<MarkazorSettingsSyncResult> LoadAsync(
        MarkazorRepositoryStatus target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        (MarkazorSettingsSyncResult result, _) = await ReadSettingsAsync(target, cancellationToken).ConfigureAwait(false);
        return result;
    }

    private async Task<(MarkazorSettingsSyncResult Result, MarkazorGitHubCommit? Head)> ReadSettingsAsync(
        MarkazorRepositoryStatus target, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(target.Owner) || string.IsNullOrWhiteSpace(target.Name)
            || string.IsNullOrWhiteSpace(target.DefaultBranch))
        {
            return (Failed("Repository setup is incomplete."), null);
        }

        MarkazorRepositorySettings repository = target.ToRepositorySettings();
        MarkazorGitHubClientResult<MarkazorGitHubCommit> head = await session.ReadBranchAsync(repository, cancellationToken).ConfigureAwait(false);
        if (!head.Succeeded || head.Value is null)
        {
            return (Failed(head), null);
        }

        MarkazorGitHubClientResult<MarkazorGitHubTree> tree = await session.ExecuteGitHubAsync(
            (client, token, ct) => client.GetTreeAsync(head.Value.TreeSha, token, recursive: true, cancellationToken: ct),
            repository, cancellationToken).ConfigureAwait(false);
        if (!tree.Succeeded || tree.Value is null)
        {
            return (Failed(tree), null);
        }

        if (tree.Value.Truncated)
        {
            return (Failed("GitHub returned an incomplete file list. Refresh to check the settings and icon versions."), null);
        }

        MarkazorGitHubTreeEntry? file = tree.Value.Entries.FirstOrDefault(static entry => entry.Path == SettingsPath);
        MarkazorGitHubTreeEntry? icon = tree.Value.Entries.FirstOrDefault(static entry => entry.Path == MarkazorRepositoryPaths.SiteIconPath);
        if (file is not null && (file.Type != "blob" || string.IsNullOrWhiteSpace(file.Sha))
            || icon is not null && (icon.Type != "blob" || string.IsNullOrWhiteSpace(icon.Sha)))
        {
            return (Failed("The repository settings or icon path does not identify a file."), null);
        }

        MarkazorSiteSettings? settings = null;
        if (file is not null)
        {
            MarkazorGitHubClientResult<MarkazorGitHubContentFile> current = await session.ExecuteGitHubAsync(
                (client, token, ct) => client.ReadFileAsync(SettingsPath, token, head.Value.Sha, ct),
                repository, cancellationToken).ConfigureAwait(false);
            if (!current.Succeeded || current.Value is null)
            {
                return (Failed(current), null);
            }

            if (current.Value.Sha != file.Sha)
            {
                return (Failed("The settings version could not be verified. Refresh before editing."), null);
            }

            try
            {
                settings = MarkazorSiteSettingsJson.Parse(current.Value.ContentText);
            }
            catch (JsonException)
            {
                return (Failed($"Unable to read {SettingsPath}. Check its JSON on GitHub and refresh."), null);
            }
        }

        MarkazorSettingsVersion version = new(target, file?.Sha, icon?.Sha);
        return (new MarkazorSettingsSyncResult(true, null, null, Version: version, Settings: settings), head.Value);
    }

    public async Task<MarkazorSettingsSyncResult> SaveAsync(
        MarkazorSiteSettings settings,
        MarkazorSettingsVersion? expected,
        MarkazorSettingsAsset? siteIcon = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (siteIcon is not null && ValidateIcon(siteIcon) is { } error)
        {
            return Failed(error);
        }

        MarkazorRepositoryStatus target = new(settings.Repository.Owner, settings.Repository.Name, settings.Repository.DefaultBranch);
        string content = MarkazorSiteSettingsJson.Serialize(settings);
        (MarkazorSettingsSyncResult current, MarkazorGitHubCommit? head) =
            await ReadSettingsAsync(target, cancellationToken).ConfigureAwait(false);
        if (!current.Succeeded || current.Version is not { } version || head is null)
        {
            return current;
        }

        bool settingsMatch = current.Settings is not null && MarkazorSiteSettingsJson.Serialize(current.Settings) == content;
        if (siteIcon is null && settingsMatch)
        {
            return current with { Message = "Settings already match the repository." };
        }

        // A new target has no confirmed files until the user has reviewed them.
        MarkazorSettingsVersion baseline = expected?.Repository == target ? expected : new(target, null, null);
        if (version.SettingsSha != baseline.SettingsSha || (siteIcon is not null && version.IconSha != baseline.IconSha))
        {
            return Conflict(current);
        }

        MarkazorRepositorySettings repository = target.ToRepositorySettings();
        MarkazorSettingsSyncResult result;
        if (siteIcon is null)
        {
            MarkazorGitHubClientResult<MarkazorGitHubContentMutationResult> write = await session.ExecuteGitHubAsync(
                (client, token, ct) => baseline.SettingsSha is null
                    ? client.CreateSettingsFileAsync(content, "Configure Markazor settings", token, cancellationToken: ct)
                    : client.UpdateSettingsFileAsync(content, "Configure Markazor settings", baseline.SettingsSha, token, cancellationToken: ct),
                repository, cancellationToken).ConfigureAwait(false);
            result = write.Succeeded && write.Value is not null
                ? new(true, write.Value.CommitSha, null, Version: baseline with { SettingsSha = write.Value.Sha })
                : Failed(write);
        }
        else
        {
            result = await SaveWithSiteIconAsync(repository, head, version, content, settingsMatch, siteIcon, cancellationToken).ConfigureAwait(false);
        }

        if (result.Kind == MarkazorGitHubClientResultKind.Conflict)
        {
            MarkazorSettingsSyncResult latest = await LoadAsync(target, cancellationToken).ConfigureAwait(false);
            return latest.Succeeded ? Conflict(latest) : latest;
        }

        return result;
    }

    private static MarkazorSettingsSyncResult Conflict(MarkazorSettingsSyncResult current) => current with
    {
        Succeeded = false,
        Kind = MarkazorGitHubClientResultKind.Conflict,
        Message = "The settings or icon on GitHub changed. Compare the repository version before saving.",
    };

    private static string? ValidateIcon(MarkazorSettingsAsset siteIcon)
    {
        string normalizedIconPath;
        try
        {
            normalizedIconPath = ContentPathPolicy.NormalizeGitHubPath(siteIcon.RepositoryPath);
        }
        catch (ArgumentException ex)
        {
            return ex.Message;
        }

        if (!string.Equals(normalizedIconPath, MarkazorRepositoryPaths.SiteIconPath, StringComparison.Ordinal))
        {
            return $"Site icon must be saved to '{MarkazorRepositoryPaths.SiteIconPath}'.";
        }

        if (!string.Equals(siteIcon.ContentType, "image/png", StringComparison.OrdinalIgnoreCase))
        {
            return "Site icon must be a PNG file.";
        }

        if (!MarkazorPngSignature.Matches(siteIcon.Content))
        {
            return "Site icon must be a valid PNG file.";
        }

        return null;
    }

    private async Task<MarkazorSettingsSyncResult> SaveWithSiteIconAsync(
        MarkazorRepositorySettings repository,
        MarkazorGitHubCommit head,
        MarkazorSettingsVersion version,
        string content,
        bool settingsMatch,
        MarkazorSettingsAsset siteIcon,
        CancellationToken cancellationToken)
    {
        string? settingsSha = settingsMatch ? version.SettingsSha : null;
        if (settingsSha is null)
        {
            MarkazorGitHubClientResult<MarkazorGitHubBlob> settingsBlob = await session.ExecuteGitHubAsync(
                (client, token, ct) => client.CreateBlobAsync(System.Text.Encoding.UTF8.GetBytes(content), token, ct),
                repository, cancellationToken).ConfigureAwait(false);
            if (!settingsBlob.Succeeded || string.IsNullOrWhiteSpace(settingsBlob.Value?.Sha))
            {
                return Failed(settingsBlob);
            }

            settingsSha = settingsBlob.Value.Sha;
        }

        MarkazorGitHubClientResult<MarkazorGitHubBlob> iconBlob = await session.ExecuteGitHubAsync(
            (client, token, ct) => client.CreateBlobAsync(siteIcon.Content, token, ct),
            repository, cancellationToken).ConfigureAwait(false);
        if (!iconBlob.Succeeded || string.IsNullOrWhiteSpace(iconBlob.Value?.Sha))
        {
            return Failed(iconBlob);
        }

        if (settingsSha == version.SettingsSha && iconBlob.Value.Sha == version.IconSha)
        {
            return new(true, null, "Settings and site icon already match the repository.", Version: version);
        }

        MarkazorGitHubClientResult<MarkazorGitHubCommitChanges> write = await session.CommitChangesAsync(
            head,
            [MarkazorGitHubTreeFileChange.UpsertBlob(SettingsPath, settingsSha),
             MarkazorGitHubTreeFileChange.UpsertBlob(MarkazorRepositoryPaths.SiteIconPath, iconBlob.Value.Sha)],
            "Configure Markazor settings", repository, cancellationToken).ConfigureAwait(false);
        return write.Succeeded && write.Value is not null
            ? new(true, write.Value.CommitSha, null, Version: version with
            {
                SettingsSha = settingsSha,
                IconSha = iconBlob.Value.Sha,
            })
            : Failed(write);
    }

    private static MarkazorSettingsSyncResult Failed<T>(MarkazorGitHubClientResult<T> result)
    {
        return Failed(
            string.IsNullOrWhiteSpace(result.Message) ? "Unable to save Markazor settings." : result.Message,
            result.Kind);
    }

    private static MarkazorSettingsSyncResult Failed(
        string message,
        MarkazorGitHubClientResultKind? kind = null)
    {
        return new MarkazorSettingsSyncResult(false, null, message, kind);
    }
}
