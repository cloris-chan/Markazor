using Markazor.Client;
using Markazor.Configuration;
using Markazor.Core.GitHub;
using Markazor.Core.Security;
using Markazor.Core.Setup;

namespace Markazor.Content;

public sealed class MarkazorContentCatalog(IMarkazorClientSession session, MarkazorOptions options) : IMarkazorContentCatalog
{
    private IReadOnlyList<MarkazorContentEntry> entries = CreateFallbackEntries(options.Articles);
    private MarkazorRepositoryStatus? repository;
    private int revision;

    public IReadOnlyList<MarkazorContentEntry> Entries => entries;

    public bool IsBuildIndexFallback { get; private set; } = true;

    public string? Warning { get; private set; }

    public Task<IReadOnlyList<MarkazorContentEntry>> RefreshAsync(CancellationToken cancellationToken = default) =>
        RefreshCoreAsync(null, cancellationToken);

    public Task<IReadOnlyList<MarkazorContentEntry>> RefreshAtCommitAsync(string commitSha, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commitSha);
        return RefreshCoreAsync(commitSha, cancellationToken);
    }

    private async Task<IReadOnlyList<MarkazorContentEntry>> RefreshCoreAsync(string? commitSha, CancellationToken cancellationToken)
    {
        int request = Interlocked.Increment(ref revision);
        try
        {
            if (session.SetupStatus is null)
            {
                _ = await session.LoadSetupStatusAsync(cancellationToken).ConfigureAwait(false);
            }

            if (request != revision)
            {
                return entries;
            }

            if (!session.IsReady || session.SetupStatus is not { } status)
            {
                repository = null;
                entries = CreateFallbackEntries(options.Articles);
                IsBuildIndexFallback = true;
                Warning = "Setup is incomplete. Showing the build-time content index.";
                return entries;
            }

            MarkazorRepositoryStatus target = status.Repository;
            SelectRepository(target);
            MarkazorRepositorySettings settings = target.ToRepositorySettings();
            MarkazorGitHubClientResult<MarkazorGitHubCommit> commit = commitSha is null
                ? await session.ReadBranchAsync(settings, cancellationToken).ConfigureAwait(false)
                : await session.ExecuteGitHubAsync((client, token, ct) => client.GetCommitAsync(commitSha, token, ct),
                    settings, cancellationToken).ConfigureAwait(false);
            if (!commit.Succeeded || commit.Value is null)
            {
                return Preserve(request, DescribeFallback(commit));
            }

            if (string.IsNullOrWhiteSpace(commit.Value.TreeSha) || (commitSha is not null && commit.Value.Sha != commitSha))
            {
                return Preserve(request, "GitHub did not confirm the requested commit. The previous content list was preserved.");
            }

            MarkazorGitHubClientResult<MarkazorGitHubTree> tree = await session.ExecuteGitHubAsync(
                (client, token, ct) => client.GetTreeAsync(commit.Value.TreeSha, token, recursive: true, cancellationToken: ct),
                settings, cancellationToken).ConfigureAwait(false);
            if (!tree.Succeeded || tree.Value is null)
            {
                return Preserve(request, DescribeFallback(tree));
            }

            if (tree.Value.Sha != commit.Value.TreeSha)
            {
                return Preserve(request, "GitHub did not return the requested tree. The previous content list was preserved.");
            }

            if (tree.Value.Truncated)
            {
                return Preserve(request, "GitHub returned a truncated repository tree. The previous content list was preserved.");
            }

            return await MergeTreeAsync(tree.Value, target, request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or FormatException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return Preserve(request, "Unable to refresh articles from GitHub. The previous list was preserved. Try Refresh again.");
        }
    }

    public void UpsertDocument(string path, string markdown, string? sha)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(markdown);

        string normalizedPath = ContentPathPolicy.NormalizeGitHubPath(path);
        _ = Interlocked.Increment(ref revision);
        SelectRepository(session.SetupStatus?.Repository);
        MarkazorContentEntry entry = new(MarkdownContent.ParseArticleMeta(normalizedPath, markdown), sha, ExistsOnGitHub: !string.IsNullOrWhiteSpace(sha))
        {
            VerifiedFor = session.SetupStatus?.Repository,
        };
        Dictionary<string, MarkazorContentEntry> updated = entries.ToDictionary(static item => item.RelativePath, StringComparer.Ordinal);
        updated[normalizedPath] = entry;
        entries = Sort(updated.Values);
    }

    public void Remove(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        _ = Interlocked.Increment(ref revision);
        SelectRepository(session.SetupStatus?.Repository);
        string normalizedPath = ContentPathPolicy.NormalizeGitHubPath(path);
        entries = [.. entries.Where(entry => !string.Equals(entry.RelativePath, normalizedPath, StringComparison.Ordinal))];
    }

    private void SelectRepository(MarkazorRepositoryStatus? target)
    {
        if (repository != target)
        {
            entries = CreateFallbackEntries(options.Articles);
            IsBuildIndexFallback = true;
            Warning = null;
            repository = target;
        }
    }

    private async Task<IReadOnlyList<MarkazorContentEntry>> MergeTreeAsync(
        MarkazorGitHubTree tree, MarkazorRepositoryStatus target, int request, CancellationToken cancellationToken)
    {
        MarkazorArticleMetadataReader metadata = new(session, target, entries);
        IEnumerable<MarkazorGitHubTreeEntry> files = tree.Entries.Where(static file => file.Type == "blob"
            && file.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            && (file.Path.StartsWith(MarkazorRepositoryPaths.PostsRoot, StringComparison.Ordinal)
                || file.Path.StartsWith(MarkazorRepositoryPaths.DraftsRoot, StringComparison.Ordinal)));
        List<MarkazorContentEntry> merged = [];
        int missingTitles = 0;
        foreach (MarkazorGitHubTreeEntry[] group in files.Chunk(4))
        {
            if (request != revision)
            {
                return entries;
            }

            MarkazorContentEntry?[] results = await Task.WhenAll(
                group.Select(file => metadata.ReadAsync(file, cancellationToken))).ConfigureAwait(false);
            for (int i = 0; i < results.Length; i++)
            {
                if (results[i] is { } article)
                {
                    merged.Add(article);
                }
                else
                {
                    missingTitles++;
                    MarkazorGitHubTreeEntry file = group[i];
                    merged.Add(new MarkazorContentEntry(MarkdownContent.ParseArticleMeta(file.Path, string.Empty),
                        file.Sha, ExistsOnGitHub: true));
                }
            }
        }

        if (request == revision && target == session.SetupStatus?.Repository)
        {
            entries = Sort(merged);
            IsBuildIndexFallback = false;
            Warning = missingTitles == 0 ? null : "Some article titles could not be verified. Showing filenames until the next refresh.";
        }

        return entries;
    }

    private IReadOnlyList<MarkazorContentEntry> Preserve(int request, string warning)
    {
        if (request == revision)
        {
            Warning = warning;
        }

        return entries;
    }

    private static string DescribeFallback<T>(MarkazorGitHubClientResult<T> result)
    {
        return result.Kind == MarkazorGitHubClientResultKind.Unauthorized
            ? "GitHub authorization is required. Showing the last available content list."
            : "The GitHub content tree could not be loaded. Showing the last available content list.";
    }

    private static IReadOnlyList<MarkazorContentEntry> CreateFallbackEntries(
        IReadOnlyList<ArticleMeta> articles)
    {
        return Sort(articles.Select(static article => new MarkazorContentEntry(article, Sha: null, ExistsOnGitHub: false)));
    }

    private static IReadOnlyList<MarkazorContentEntry> Sort(
        IEnumerable<MarkazorContentEntry> contentEntries)
    {
        return
        [
            .. contentEntries
                .OrderByDescending(static entry => entry.IsDraft)
                .ThenByDescending(static entry => entry.Article.PublishedAtUtc)
                .ThenBy(static entry => entry.RelativePath, StringComparer.Ordinal),
        ];
    }
}
