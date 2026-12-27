using Markazor.Core.GitHub;
using Markazor.Core.Setup;

namespace Markazor.Client;

internal static class MarkazorGitHubOperations
{
    public static MarkazorRepositorySettings ToRepositorySettings(this MarkazorRepositoryStatus target) =>
        new() { Owner = target.Owner, Name = target.Name, DefaultBranch = target.DefaultBranch };

    extension(IMarkazorClientSession session)
    {
        public async Task<MarkazorGitHubClientResult<MarkazorGitHubCommit>> ReadBranchAsync(MarkazorRepositorySettings? repository = null, CancellationToken cancellationToken = default)
        {
            string branch = repository?.DefaultBranch ?? session.SetupStatus!.Repository.DefaultBranch;
            MarkazorGitHubClientResult<MarkazorGitHubRef> head = await session.ExecuteGitHubAsync(
                (client, token, ct) => client.GetBranchRefAsync(branch, token, ct), repository, cancellationToken).ConfigureAwait(false);
            if (!head.Succeeded || string.IsNullOrWhiteSpace(head.Value?.Sha))
            {
                return new(head.Succeeded ? MarkazorGitHubClientResultKind.Error : head.Kind, null, head.StatusCode, head.Message ?? "GitHub returned an incomplete branch reference.");
            }

            MarkazorGitHubClientResult<MarkazorGitHubCommit> commit = await session.ExecuteGitHubAsync(
                (client, token, ct) => client.GetCommitAsync(head.Value.Sha, token, ct), repository, cancellationToken).ConfigureAwait(false);
            return commit.Succeeded && !string.IsNullOrWhiteSpace(commit.Value?.TreeSha)
                ? commit with { Value = commit.Value with { Sha = head.Value.Sha } }
                : commit with { Kind = commit.Succeeded ? MarkazorGitHubClientResultKind.Error : commit.Kind, Value = null, Message = commit.Message ?? "GitHub returned an incomplete commit." };
        }

        public async Task<MarkazorGitHubClientResult<MarkazorGitHubCommitChanges>> CommitChangesAsync(
            MarkazorGitHubCommit parent, IReadOnlyCollection<MarkazorGitHubTreeFileChange> changes, string message,
            MarkazorRepositorySettings? repository = null, CancellationToken cancellationToken = default)
        {
            MarkazorGitHubClientResult<MarkazorGitHubTree> tree = await session.ExecuteGitHubAsync(
                (client, token, ct) => client.CreateTreeAsync(parent.TreeSha, changes, token, ct), repository, cancellationToken).ConfigureAwait(false);
            if (!tree.Succeeded || string.IsNullOrWhiteSpace(tree.Value?.Sha))
            {
                return Failed(tree);
            }

            // A tree creation response can omit nested files. Resolve inline writes against
            // this exact tree before advancing the branch, never against a later branch head.
            string treeSha = tree.Value.Sha;
            Dictionary<string, string>? versions = ResolveInlineBlobShas(changes, tree.Value);
            if (versions is null)
            {
                MarkazorGitHubClientResult<MarkazorGitHubTree> expanded = await session.ExecuteGitHubAsync(
                    (client, token, ct) => client.GetTreeAsync(treeSha, token, recursive: true, cancellationToken: ct),
                    repository, cancellationToken).ConfigureAwait(false);
                if (!expanded.Succeeded || expanded.Value is null)
                {
                    return Failed(expanded);
                }

                versions = ResolveInlineBlobShas(changes, expanded.Value);
                if (expanded.Value.Sha != treeSha || versions is null)
                {
                    return new(MarkazorGitHubClientResultKind.Error, null, expanded.StatusCode,
                        "GitHub did not confirm the new file versions. The branch was not updated.");
                }
            }

            MarkazorGitHubClientResult<MarkazorGitHubCommit> commit = await session.ExecuteGitHubAsync(
                (client, token, ct) => client.CreateCommitAsync(message, treeSha, parent.Sha, token, ct), repository, cancellationToken).ConfigureAwait(false);
            if (!commit.Succeeded || string.IsNullOrWhiteSpace(commit.Value?.Sha))
            {
                return Failed(commit);
            }

            string branch = repository?.DefaultBranch ?? session.SetupStatus!.Repository.DefaultBranch;
            MarkazorGitHubClientResult<MarkazorGitHubRef> update = await session.ExecuteGitHubAsync(
                (client, token, ct) => client.UpdateBranchRefAsync(branch, commit.Value.Sha, token, cancellationToken: ct), repository, cancellationToken).ConfigureAwait(false);
            return update.Succeeded
                ? new(MarkazorGitHubClientResultKind.Success, new(commit.Value.Sha, versions), update.StatusCode, null)
                : Failed(update, refUpdate: true);
        }
    }

    private static Dictionary<string, string>? ResolveInlineBlobShas(
        IReadOnlyCollection<MarkazorGitHubTreeFileChange> changes, MarkazorGitHubTree tree)
    {
        HashSet<string> paths = changes.Where(static change => change.Content is not null)
            .Select(static change => change.Path).ToHashSet(StringComparer.Ordinal);
        if (paths.Count == 0)
        {
            return [];
        }

        Dictionary<string, string> versions = tree.Entries
            .Where(entry => entry.Type == "blob" && !string.IsNullOrWhiteSpace(entry.Sha) && paths.Contains(entry.Path))
            .ToDictionary(static entry => entry.Path, static entry => entry.Sha, StringComparer.Ordinal);
        return versions.Count == paths.Count ? versions : null;
    }

    private static MarkazorGitHubClientResult<MarkazorGitHubCommitChanges> Failed<T>(MarkazorGitHubClientResult<T> result, bool refUpdate = false)
    {
        MarkazorGitHubClientResultKind kind = result.Succeeded || (result.Kind == MarkazorGitHubClientResultKind.Conflict && !refUpdate)
            ? MarkazorGitHubClientResultKind.Error : result.Kind;
        return new(kind, null, result.StatusCode, result.Message ?? "GitHub returned incomplete commit data.");
    }
}

internal sealed record MarkazorGitHubCommitChanges(string CommitSha, IReadOnlyDictionary<string, string> InlineBlobShas);
