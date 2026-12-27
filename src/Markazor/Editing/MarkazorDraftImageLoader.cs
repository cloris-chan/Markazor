using Markazor.Client;
using Markazor.Core.GitHub;
using Markazor.Core.Setup;

namespace Markazor.Editing;

internal static class MarkazorDraftImageLoader
{
    public static async Task<IReadOnlyList<MarkazorEditorAsset>> LoadAsync(
        IMarkazorClientSession session, MarkazorRepositoryStatus target, IEnumerable<string> urls, CancellationToken cancellationToken)
    {
        Dictionary<string, string> paths = new(StringComparer.Ordinal);
        foreach (string url in urls)
        {
            if (MarkazorDraftImages.GetDraftPath(url) is { } path
                && MarkazorDraftImages.ValidFileName(path[MarkazorRepositoryPaths.DraftAssetsRoot.Length..]))
            {
                paths.TryAdd(path, url);
            }
        }

        if (paths.Count == 0)
        {
            return [];
        }

        MarkazorRepositorySettings repository = target.ToRepositorySettings();
        MarkazorGitHubClientResult<MarkazorGitHubCommit> head = await session.ReadBranchAsync(repository, cancellationToken).ConfigureAwait(false);
        if (!head.Succeeded || head.Value is null)
        {
            throw new HttpRequestException("Unable to read the current branch for draft images.");
        }

        MarkazorGitHubClientResult<MarkazorGitHubTree> tree = await session.ExecuteGitHubAsync(
            (client, token, ct) => client.GetTreeAsync(head.Value.TreeSha, token, recursive: true, cancellationToken: ct),
            repository, cancellationToken).ConfigureAwait(false);
        if (!tree.Succeeded || tree.Value is null || tree.Value.Truncated)
        {
            throw new HttpRequestException("Unable to verify the draft image list.");
        }

        List<MarkazorEditorAsset> loaded = [];
        foreach (MarkazorGitHubTreeEntry entry in tree.Value.Entries)
        {
            if (entry.Type != "blob" || !paths.TryGetValue(entry.Path, out string? url))
            {
                continue;
            }

            MarkazorGitHubClientResult<byte[]> response = await session.ExecuteGitHubAsync(
                (client, token, ct) => client.ReadBlobBytesAsync(entry.Sha, token, MarkazorEditorAsset.MaxBytes, ct),
                repository, cancellationToken).ConfigureAwait(false);
            if (response.Succeeded && response.Value is { } bytes)
            {
                loaded.Add(new(entry.Path, url, MarkazorEditorAsset.GetContentType(entry.Path), bytes));
            }
        }

        return loaded;
    }
}
