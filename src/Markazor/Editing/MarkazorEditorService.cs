using System.Text;
using Markazor.Client;
using Markazor.Content;
using Markazor.Core.GitHub;
using Markazor.Core.Security;
using Markazor.Core.Setup;

namespace Markazor.Editing;

public sealed class MarkazorEditorService(IMarkazorClientSession session, IMarkazorContentCatalog catalog) : IMarkazorEditorService
{
    public async Task<MarkazorEditorOperationResult<MarkazorEditorDocument>> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!await EnsureReadyAsync(cancellationToken).ConfigureAwait(false))
        {
            return UnauthorizedDocument();
        }

        MarkazorGitHubClientResult<MarkazorGitHubContentFile> result = await session.ExecuteGitHubAsync((client, token, tokenCancellation) => client.ReadFileAsync(path, token, cancellationToken: tokenCancellation), cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded || result.Value is null)
        {
            return FailedDocument(result);
        }

        MarkazorEditorDocument document = new(result.Value.Path, result.Value.ContentText, result.Value.Sha);
        catalog.UpsertDocument(document.Path, document.Markdown, document.Sha);

        return new MarkazorEditorOperationResult<MarkazorEditorDocument>(true, document, null);
    }

    public async Task<MarkazorEditorOperationResult<MarkazorEditorDocument>> SaveAsync(string path, string markdown, string? sha, IReadOnlyList<MarkazorEditorAsset>? assets = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(markdown);

        if (!await EnsureReadyAsync(cancellationToken).ConfigureAwait(false))
        {
            return UnauthorizedDocument();
        }

        try
        {
            path = ContentPathPolicy.NormalizeGitHubPath(path);
        }
        catch (ArgumentException ex)
        {
            return FailedDocument(ex.Message);
        }

        bool draft = path.StartsWith(MarkazorRepositoryPaths.DraftsRoot, StringComparison.Ordinal);
        if (!path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            || (!draft && !path.StartsWith(MarkazorRepositoryPaths.PostsRoot, StringComparison.Ordinal)))
        {
            return FailedDocument("Articles must be Markdown files under drafts/ or posts/.");
        }

        if (string.IsNullOrWhiteSpace(sha) && !MarkdownContent.IsFlatDraftMarkdownPath(path, MarkazorRepositoryPaths.DraftsRoot))
        {
            return FailedDocument("Save new articles as Markdown files directly under drafts/, then use Publish.");
        }

        if (draft && !MarkdownContent.ParseArticleMeta(path, markdown).IsDraft)
        {
            return FailedDocument($"'{path}' is under drafts/. Use Publish to make it public.");
        }

        IReadOnlyList<MarkazorEditorAsset> referencedAssets = GetReferencedAssets(markdown, assets);
        if (!draft || referencedAssets.Count > 0)
        {
            return await SaveAtRevisionAsync(path, markdown, sha, referencedAssets, cancellationToken).ConfigureAwait(false);
        }

        MarkazorGitHubClientResult<MarkazorGitHubContentMutationResult> result = await session.ExecuteGitHubAsync(
            (client, token, tokenCancellation) => string.IsNullOrWhiteSpace(sha)
                ? client.CreateFileAsync(path, markdown, $"Create {path}", token, cancellationToken: tokenCancellation)
                : client.UpdateFileAsync(path, markdown, $"Update {path}", sha, token, cancellationToken: tokenCancellation), cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded || result.Value is null)
        {
            MarkazorEditorConflict? conflict = result.Kind == MarkazorGitHubClientResultKind.Conflict ? await LoadConflictAsync(path, markdown, cancellationToken).ConfigureAwait(false) : null;

            return new MarkazorEditorOperationResult<MarkazorEditorDocument>(false, null, Describe(result), result.Kind, conflict);
        }

        MarkazorEditorDocument document = new(path, markdown, result.Value.Sha);
        catalog.UpsertDocument(document.Path, document.Markdown, document.Sha);

        return new MarkazorEditorOperationResult<MarkazorEditorDocument>(true, document, null);
    }

    public async Task<MarkazorEditorOperationResult> DeleteAsync(string path, string? sha, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (string.IsNullOrWhiteSpace(sha))
        {
            return new MarkazorEditorOperationResult(false, "The current file sha is required before delete.");
        }

        if (!await EnsureReadyAsync(cancellationToken).ConfigureAwait(false))
        {
            return new MarkazorEditorOperationResult(false, "GitHub authorization is required.");
        }

        MarkazorGitHubClientResult<MarkazorGitHubContentMutationResult> result = await session.ExecuteGitHubAsync((client, token, tokenCancellation) => client.DeleteFileAsync(path, $"Delete {path}", sha, token, cancellationToken: tokenCancellation), cancellationToken: cancellationToken).ConfigureAwait(false);

        if (result.Succeeded)
        {
            catalog.Remove(path);

            return new MarkazorEditorOperationResult(true, null);
        }

        MarkazorEditorConflict? conflict = result.Kind == MarkazorGitHubClientResultKind.Conflict ? await LoadConflictAsync(path, string.Empty, cancellationToken).ConfigureAwait(false) : null;

        return new MarkazorEditorOperationResult(false, Describe(result), result.Kind, conflict);
    }

    public async Task<MarkazorEditorOperationResult<MarkazorEditorDocument>> PublishDraftAsync(string draftPath, string markdown, string? draftSha, IReadOnlyList<MarkazorEditorAsset>? assets = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(draftPath);
        ArgumentNullException.ThrowIfNull(markdown);

        if (!await EnsureReadyAsync(cancellationToken).ConfigureAwait(false))
        {
            return UnauthorizedDocument();
        }

        string normalizedDraftPath;
        try
        {
            normalizedDraftPath = ContentPathPolicy.NormalizeGitHubPath(draftPath);
        }
        catch (ArgumentException ex)
        {
            return FailedDocument(ex.Message);
        }

        string draftRoot = MarkazorRepositoryPaths.DraftsRoot;
        string postRoot = MarkazorRepositoryPaths.PostsRoot;
        if (!MarkdownContent.IsFlatDraftMarkdownPath(normalizedDraftPath, draftRoot))
        {
            return FailedDocument($"Only flat Markdown files under {draftRoot} can be published.");
        }

        if (!MarkdownContent.TryCreatePublishedPathFromDraft(normalizedDraftPath, draftRoot, postRoot, out string? publishedPath)
            || string.IsNullOrWhiteSpace(publishedPath))
        {
            return FailedDocument($"Draft {normalizedDraftPath} cannot be mapped to a published content path.");
        }

        IReadOnlyList<MarkazorEditorAsset> referencedAssets = GetReferencedAssets(markdown, assets);
        MarkazorRepositoryStatus target = session.SetupStatus!.Repository;
        MarkazorRepositorySettings repository = target.ToRepositorySettings();
        MarkazorGitHubClientResult<MarkazorGitHubCommit> baseCommit = await session.ReadBranchAsync(repository, cancellationToken).ConfigureAwait(false);
        if (!baseCommit.Succeeded || baseCommit.Value is null)
        {
            return FailedDocument(baseCommit);
        }

        MarkazorGitHubClientResult<MarkazorGitHubTree> baseTree = await session.ExecuteGitHubAsync(
            (client, token, tokenCancellation) => client.GetTreeAsync(baseCommit.Value.TreeSha, token, recursive: true, cancellationToken: tokenCancellation), repository, cancellationToken).ConfigureAwait(false);

        if (!baseTree.Succeeded || baseTree.Value is null)
        {
            return FailedDocument(baseTree);
        }

        if (baseTree.Value.Truncated)
        {
            return FailedDocument("GitHub returned a truncated repository tree. Publish was stopped.");
        }

        Dictionary<string, MarkazorGitHubTreeEntry> treeEntries = baseTree.Value.Entries.ToDictionary(static entry => entry.Path, StringComparer.Ordinal);
        bool removeDraft;
        if (treeEntries.TryGetValue(normalizedDraftPath, out MarkazorGitHubTreeEntry? draftEntry))
        {
            if (!string.Equals(draftEntry.Type, "blob", StringComparison.Ordinal))
            {
                return FailedDocument($"Draft {normalizedDraftPath} is not a file.");
            }

            if (string.IsNullOrWhiteSpace(draftSha))
            {
                return new MarkazorEditorOperationResult<MarkazorEditorDocument>(
                    false,
                    null,
                    $"Draft {normalizedDraftPath} already exists on GitHub. Load it before publishing.",
                    MarkazorGitHubClientResultKind.Conflict);
            }

            if (!string.Equals(draftEntry.Sha, draftSha, StringComparison.Ordinal))
            {
                return new MarkazorEditorOperationResult<MarkazorEditorDocument>(
                    false,
                    null,
                    DescribeConflict(),
                    MarkazorGitHubClientResultKind.Conflict,
                    await LoadConflictAsync(normalizedDraftPath, markdown, cancellationToken).ConfigureAwait(false));
            }

            removeDraft = true;
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(draftSha))
            {
                return new MarkazorEditorOperationResult<MarkazorEditorDocument>(
                    false,
                    null,
                    $"Draft {normalizedDraftPath} was removed on GitHub.",
                    MarkazorGitHubClientResultKind.NotFound);
            }

            removeDraft = false;
        }

        if (treeEntries.ContainsKey(publishedPath))
        {
            return new MarkazorEditorOperationResult<MarkazorEditorDocument>(
                false,
                null,
                $"Publish destination {publishedPath} already exists.",
                MarkazorGitHubClientResultKind.Conflict);
        }

        string publishedMarkdown = MarkdownContent.MarkAsPublished(markdown);
        string? publicationError = await ValidatePublicationsAsync(
            target, baseTree.Value, [new MarkazorEditorDocument(publishedPath, publishedMarkdown, null)], cancellationToken).ConfigureAwait(false);
        if (publicationError is not null)
        {
            return FailedDocument(publicationError);
        }

        List<MarkazorGitHubTreeFileChange> changes = [MarkazorGitHubTreeFileChange.Upsert(publishedPath, publishedMarkdown),];
        if (removeDraft)
        {
            changes.Add(MarkazorGitHubTreeFileChange.Remove(normalizedDraftPath));
        }

        MarkazorEditorOperationResult assetResult = await AddAssetsAsync(referencedAssets, treeEntries, changes, repository, cancellationToken).ConfigureAwait(false);
        if (!assetResult.Succeeded)
        {
            return new(false, null, assetResult.Message, assetResult.Kind);
        }

        MarkazorGitHubClientResult<MarkazorGitHubCommitChanges> write = await session.CommitChangesAsync(baseCommit.Value, changes, $"Publish {publishedPath}", repository, cancellationToken).ConfigureAwait(false);
        if (!write.Succeeded || write.Value is null)
        {
            MarkazorEditorConflict? updateConflict = write.Kind == MarkazorGitHubClientResultKind.Conflict && removeDraft
                ? await LoadConflictAsync(normalizedDraftPath, markdown, cancellationToken).ConfigureAwait(false)
                : null;
            return new(false, null, Describe(write), write.Kind, updateConflict);
        }

        string? publishedSha = write.Value.Tree.Entries
            .FirstOrDefault(entry => string.Equals(entry.Path, publishedPath, StringComparison.Ordinal)
                && string.Equals(entry.Type, "blob", StringComparison.Ordinal))
            ?.Sha;
        MarkazorEditorDocument document = new(publishedPath, publishedMarkdown, publishedSha);
        if (removeDraft)
        {
            catalog.Remove(normalizedDraftPath);
        }

        catalog.UpsertDocument(document.Path, document.Markdown, document.Sha);

        return new MarkazorEditorOperationResult<MarkazorEditorDocument>(true, document, null);
    }

    public async Task<MarkazorBatchPublishResult> PublishDraftsAsync(
        IReadOnlyList<MarkazorDraftSelection> drafts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(drafts);

        if (drafts.Count == 0)
        {
            return FailedBatch("Select at least one draft to publish.");
        }

        if (!await EnsureReadyAsync(cancellationToken).ConfigureAwait(false))
        {
            return FailedBatch("GitHub authorization is required.", MarkazorGitHubClientResultKind.Unauthorized);
        }

        MarkazorRepositoryStatus target = session.SetupStatus!.Repository;
        MarkazorRepositorySettings repository = target.ToRepositorySettings();
        HashSet<string> paths = new(StringComparer.Ordinal);
        List<MarkazorDraftSelection> selection = new(drafts.Count);
        foreach (MarkazorDraftSelection draft in drafts)
        {
            if (draft.Repository != target || string.IsNullOrWhiteSpace(draft.Sha))
            {
                return FailedBatch($"Review and select {draft.Path} again. Its repository or version could not be confirmed.",
                    MarkazorGitHubClientResultKind.Conflict);
            }

            string path;
            try
            {
                path = ContentPathPolicy.NormalizeGitHubPath(draft.Path);
            }
            catch (ArgumentException ex)
            {
                return FailedBatch(ex.Message);
            }

            if (!MarkdownContent.IsFlatDraftMarkdownPath(path, MarkazorRepositoryPaths.DraftsRoot))
            {
                return FailedBatch($"Only flat Markdown files under {MarkazorRepositoryPaths.DraftsRoot} can be published.");
            }

            if (!paths.Add(path))
            {
                return FailedBatch($"Draft {path} was selected more than once.");
            }

            selection.Add(draft with { Path = path });
        }

        for (int attempt = 1; attempt <= 2; attempt++)
        {
            MarkazorBatchPublishResult result = await PublishDraftsAttemptAsync(selection, repository, attempt, cancellationToken).ConfigureAwait(false);

            if (result.Succeeded || !result.Retryable || attempt == 2)
            {
                return result;
            }
        }

        return FailedBatch("The branch changed while publishing.", MarkazorGitHubClientResultKind.Conflict, attemptCount: 2);
    }

    private async Task<MarkazorEditorOperationResult<MarkazorEditorDocument>> SaveAtRevisionAsync(
        string normalizedPath, string markdown, string? sha, IReadOnlyList<MarkazorEditorAsset> assets, CancellationToken cancellationToken)
    {
        MarkazorRepositoryStatus target = session.SetupStatus!.Repository;
        MarkazorRepositorySettings repository = target.ToRepositorySettings();
        MarkazorGitHubClientResult<MarkazorGitHubCommit> baseCommit = await session.ReadBranchAsync(repository, cancellationToken).ConfigureAwait(false);
        if (!baseCommit.Succeeded || baseCommit.Value is null)
        {
            return FailedDocument(baseCommit);
        }

        MarkazorGitHubClientResult<MarkazorGitHubTree> baseTree = await session.ExecuteGitHubAsync((client, token, tokenCancellation) => client.GetTreeAsync(baseCommit.Value.TreeSha, token, recursive: true, cancellationToken: tokenCancellation), repository, cancellationToken).ConfigureAwait(false);

        if (!baseTree.Succeeded || baseTree.Value is null)
        {
            return FailedDocument(baseTree);
        }

        if (baseTree.Value.Truncated)
        {
            return FailedDocument("GitHub returned a truncated repository tree. Save was stopped.");
        }

        Dictionary<string, MarkazorGitHubTreeEntry> treeEntries = baseTree.Value.Entries.ToDictionary(static entry => entry.Path, StringComparer.Ordinal);

        if (treeEntries.TryGetValue(normalizedPath, out MarkazorGitHubTreeEntry? currentEntry))
        {
            if (string.IsNullOrWhiteSpace(sha)
                || !string.Equals(currentEntry.Sha, sha, StringComparison.Ordinal))
            {
                return new MarkazorEditorOperationResult<MarkazorEditorDocument>(false, null, DescribeConflict(), MarkazorGitHubClientResultKind.Conflict, await LoadConflictAsync(normalizedPath, markdown, cancellationToken).ConfigureAwait(false));
            }
        }
        else if (!string.IsNullOrWhiteSpace(sha))
        {
            return new MarkazorEditorOperationResult<MarkazorEditorDocument>(false, null, "The file was not found on GitHub.", MarkazorGitHubClientResultKind.NotFound);
        }

        if (normalizedPath.StartsWith(MarkazorRepositoryPaths.PostsRoot, StringComparison.Ordinal))
        {
            string? publicationError = await ValidatePublicationsAsync(
                target, baseTree.Value, [new MarkazorEditorDocument(normalizedPath, markdown, sha)], cancellationToken).ConfigureAwait(false);
            if (publicationError is not null)
            {
                return FailedDocument(publicationError);
            }
        }

        MarkazorGitHubClientResult<MarkazorGitHubBlob> documentBlob = await session.ExecuteGitHubAsync(
            (client, token, ct) => client.CreateBlobAsync(Encoding.UTF8.GetBytes(markdown), token, ct),
            repository, cancellationToken).ConfigureAwait(false);

        if (!documentBlob.Succeeded || string.IsNullOrWhiteSpace(documentBlob.Value?.Sha))
        {
            return FailedDocument(documentBlob);
        }

        List<MarkazorGitHubTreeFileChange> changes = [MarkazorGitHubTreeFileChange.UpsertBlob(normalizedPath, documentBlob.Value.Sha),];
        MarkazorEditorOperationResult assetResult = await AddAssetsAsync(assets, treeEntries, changes, repository, cancellationToken).ConfigureAwait(false);
        if (!assetResult.Succeeded)
        {
            return new(false, null, assetResult.Message, assetResult.Kind);
        }

        string message = string.IsNullOrWhiteSpace(sha) ? $"Create {normalizedPath}" : $"Update {normalizedPath}";
        MarkazorGitHubClientResult<MarkazorGitHubCommitChanges> write = await session.CommitChangesAsync(baseCommit.Value, changes, message, repository, cancellationToken).ConfigureAwait(false);
        if (!write.Succeeded || write.Value is null)
        {
            MarkazorEditorConflict? updateConflict = write.Kind == MarkazorGitHubClientResultKind.Conflict
                ? await LoadConflictAsync(normalizedPath, markdown, cancellationToken).ConfigureAwait(false)
                : null;
            return new(false, null, Describe(write), write.Kind, updateConflict);
        }

        MarkazorEditorDocument document = new(normalizedPath, markdown, documentBlob.Value.Sha);
        catalog.UpsertDocument(document.Path, document.Markdown, document.Sha);

        return new MarkazorEditorOperationResult<MarkazorEditorDocument>(true, document, null);
    }

    private async Task<MarkazorBatchPublishResult> PublishDraftsAttemptAsync(
        List<MarkazorDraftSelection> drafts, MarkazorRepositorySettings repository, int attempt, CancellationToken cancellationToken)
    {
        MarkazorGitHubClientResult<MarkazorGitHubCommit> baseCommit = await session.ReadBranchAsync(repository, cancellationToken).ConfigureAwait(false);
        if (!baseCommit.Succeeded || baseCommit.Value is null)
        {
            return FailedBatch(baseCommit, attempt);
        }

        MarkazorGitHubClientResult<MarkazorGitHubTree> baseTree = await session.ExecuteGitHubAsync(
            (client, token, ct) => client.GetTreeAsync(baseCommit.Value.TreeSha, token, recursive: true, cancellationToken: ct),
            repository, cancellationToken).ConfigureAwait(false);

        if (!baseTree.Succeeded || baseTree.Value is null)
        {
            return FailedBatch(baseTree, attempt);
        }

        if (baseTree.Value.Truncated)
        {
            return FailedBatch("GitHub returned a truncated repository tree. Batch publish was stopped.", attemptCount: attempt);
        }

        Dictionary<string, MarkazorGitHubTreeEntry> treeEntries = baseTree.Value.Entries.ToDictionary(static entry => entry.Path, StringComparer.Ordinal);
        List<string> conflicts = [];
        List<string> destinations = new(drafts.Count);
        foreach (MarkazorDraftSelection draft in drafts)
        {
            if (!treeEntries.TryGetValue(draft.Path, out MarkazorGitHubTreeEntry? entry)
                || entry.Type != "blob" || entry.Sha != draft.Sha)
            {
                conflicts.Add($"{draft.Path} changed or was removed");
            }

            if (!MarkdownContent.TryCreatePublishedPathFromDraft(draft.Path, MarkazorRepositoryPaths.DraftsRoot,
                MarkazorRepositoryPaths.PostsRoot, out string? publishedPath) || publishedPath is null)
            {
                return FailedBatch($"Draft {draft.Path} cannot be mapped to a published content path.", attemptCount: attempt);
            }

            if (treeEntries.ContainsKey(publishedPath))
            {
                conflicts.Add($"Publish destination {publishedPath} already exists");
            }

            destinations.Add(publishedPath);
        }

        if (conflicts.Count != 0)
        {
            return FailedBatch($"{string.Join(". ", conflicts)}. Review the files and select the drafts again.",
                MarkazorGitHubClientResultKind.Conflict, attempt);
        }

        List<MarkazorGitHubTreeFileChange> changes = new(drafts.Count * 2);
        List<MarkazorEditorDocument> publishedDocuments = new(drafts.Count);
        for (int index = 0; index < drafts.Count; index++)
        {
            MarkazorDraftSelection draft = drafts[index];
            MarkazorGitHubClientResult<MarkazorGitHubBlob> blob = await session.ExecuteGitHubAsync(
                (client, token, ct) => client.ReadBlobAsync(draft.Sha, token, ct), repository, cancellationToken).ConfigureAwait(false);
            if (!blob.Succeeded || blob.Value is null)
            {
                return FailedBatch(blob, attempt);
            }

            string publishedPath = destinations[index];
            string publishedMarkdown = MarkdownContent.MarkAsPublished(blob.Value.ContentText);
            changes.Add(MarkazorGitHubTreeFileChange.Upsert(publishedPath, publishedMarkdown));
            changes.Add(MarkazorGitHubTreeFileChange.Remove(draft.Path));
            publishedDocuments.Add(new MarkazorEditorDocument(publishedPath, publishedMarkdown, null));
        }

        string? publicationError = await ValidatePublicationsAsync(
            drafts[0].Repository, baseTree.Value, publishedDocuments, cancellationToken).ConfigureAwait(false);
        if (publicationError is not null)
        {
            return FailedBatch(publicationError, attemptCount: attempt);
        }

        string message = drafts.Count == 1 ? $"Publish {destinations[0]}" : $"Publish {drafts.Count} drafts";
        MarkazorGitHubClientResult<MarkazorGitHubCommitChanges> write = await session.CommitChangesAsync(
            baseCommit.Value, changes, message, repository, cancellationToken).ConfigureAwait(false);
        if (!write.Succeeded || write.Value is null)
        {
            return FailedBatch(write, attempt, retryable: write.Kind == MarkazorGitHubClientResultKind.Conflict);
        }

        Dictionary<string, string> createdShas = write.Value.Tree.Entries
            .Where(static entry => string.Equals(entry.Type, "blob", StringComparison.Ordinal))
            .ToDictionary(static entry => entry.Path, static entry => entry.Sha, StringComparer.Ordinal);

        for (int index = 0; index < publishedDocuments.Count; index++)
        {
            MarkazorEditorDocument document = publishedDocuments[index];
            string? publishedSha = createdShas.GetValueOrDefault(document.Path);
            document = document with { Sha = publishedSha };
            publishedDocuments[index] = document;
            catalog.Remove(drafts[index].Path);
            catalog.UpsertDocument(document.Path, document.Markdown, document.Sha);
        }

        return new MarkazorBatchPublishResult(true, publishedDocuments, write.Value.CommitSha, null, AttemptCount: attempt);
    }

    private async Task<string?> ValidatePublicationsAsync(
        MarkazorRepositoryStatus target, MarkazorGitHubTree tree, IReadOnlyList<MarkazorEditorDocument> updates,
        CancellationToken cancellationToken)
    {
        PublishedArticleValidator validator = new();
        HashSet<string> replaced = new(StringComparer.Ordinal);
        foreach (MarkazorEditorDocument document in updates)
        {
            if (validator.ValidateAndAdd(MarkdownContent.ParseArticleMeta(document.Path, document.Markdown)) is { } error)
            {
                return error;
            }

            _ = replaced.Add(document.Path);
        }

        // Only reuse metadata parsed from the exact blob in the tree we will commit against.
        Dictionary<string, MarkazorContentEntry> verified = catalog.Entries
            .Where(entry => entry.VerifiedFor == target)
            .ToDictionary(static entry => entry.RelativePath, StringComparer.Ordinal);
        MarkazorRepositorySettings repository = target.ToRepositorySettings();
        foreach (MarkazorGitHubTreeEntry entry in tree.Entries)
        {
            if (entry.Type != "blob" || !entry.Path.StartsWith(MarkazorRepositoryPaths.PostsRoot, StringComparison.Ordinal)
                || !entry.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || replaced.Contains(entry.Path))
            {
                continue;
            }

            ArticleMeta article;
            if (verified.TryGetValue(entry.Path, out MarkazorContentEntry? cached) && cached.Sha == entry.Sha)
            {
                article = cached.Article;
            }
            else
            {
                MarkazorGitHubClientResult<MarkazorGitHubBlob> blob = await session.ExecuteGitHubAsync(
                    (client, token, ct) => client.ReadBlobAsync(entry.Sha, token, ct), repository, cancellationToken).ConfigureAwait(false);
                if (!blob.Succeeded || blob.Value is null || blob.Value.Sha != entry.Sha)
                {
                    return $"Could not verify the published route for '{entry.Path}'. Refresh and try again.";
                }

                article = MarkdownContent.ParseArticleMeta(entry.Path, blob.Value.ContentText);
            }

            if (validator.ValidateAndAdd(article) is { } error)
            {
                return error;
            }
        }

        return null;
    }

    private async Task<MarkazorEditorOperationResult> AddAssetsAsync(
        IReadOnlyList<MarkazorEditorAsset> assets, Dictionary<string, MarkazorGitHubTreeEntry> treeEntries,
        List<MarkazorGitHubTreeFileChange> changes, MarkazorRepositorySettings repository, CancellationToken cancellationToken)
    {
        foreach (MarkazorEditorAsset asset in assets)
        {
            string path;
            try
            {
                path = ContentPathPolicy.NormalizeGitHubPath(asset.RepositoryPath);
            }
            catch (ArgumentException exception)
            {
                return new(false, exception.Message);
            }

            if (!IsAssetPathAllowed(path))
            {
                return new(false, $"Asset path '{path}' is not under the configured asset root.");
            }

            if (!treeEntries.ContainsKey(path))
            {
                MarkazorGitHubClientResult<MarkazorGitHubBlob> blob = await session.ExecuteGitHubAsync(
                    (client, token, ct) => client.CreateBlobAsync(asset.Content, token, ct), repository, cancellationToken).ConfigureAwait(false);
                if (!blob.Succeeded || string.IsNullOrWhiteSpace(blob.Value?.Sha))
                {
                    return new(false, Describe(blob), blob.Kind);
                }

                changes.Add(MarkazorGitHubTreeFileChange.UpsertBlob(path, blob.Value.Sha));
            }
        }

        return new(true, null);
    }

    private async Task<bool> EnsureReadyAsync(CancellationToken cancellationToken)
    {
        if (session.SetupStatus is null)
        {
            _ = await session.LoadSetupStatusAsync(cancellationToken).ConfigureAwait(false);
        }

        return session.IsReady && await session.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    private async Task<MarkazorEditorConflict?> LoadConflictAsync(string path, string localMarkdown, CancellationToken cancellationToken)
    {
        MarkazorGitHubClientResult<MarkazorGitHubContentFile> remote = await session.ExecuteGitHubAsync((client, token, tokenCancellation) => client.ReadFileAsync(path, token, cancellationToken: tokenCancellation), cancellationToken: cancellationToken).ConfigureAwait(false);

        return remote.Succeeded && remote.Value is not null && !string.IsNullOrWhiteSpace(remote.Value.Sha)
            ? new MarkazorEditorConflict(remote.Value.Path, localMarkdown, remote.Value.ContentText, remote.Value.Sha)
            : null;
    }

    private static MarkazorEditorOperationResult<MarkazorEditorDocument> UnauthorizedDocument()
    {
        return new MarkazorEditorOperationResult<MarkazorEditorDocument>(false, null, "GitHub authorization is required.", MarkazorGitHubClientResultKind.Unauthorized);
    }

    private static MarkazorEditorOperationResult<MarkazorEditorDocument> FailedDocument<T>(
        MarkazorGitHubClientResult<T> result)
    {
        return new MarkazorEditorOperationResult<MarkazorEditorDocument>(false, null, Describe(result), result.Kind);
    }

    private static MarkazorEditorOperationResult<MarkazorEditorDocument> FailedDocument(string message)
    {
        return new MarkazorEditorOperationResult<MarkazorEditorDocument>(false, null, message);
    }

    private static MarkazorBatchPublishResult FailedBatch<T>(MarkazorGitHubClientResult<T> result, int attemptCount, bool retryable = false)
    {
        return FailedBatch(Describe(result), result.Kind, attemptCount, retryable);
    }

    private static MarkazorBatchPublishResult FailedBatch(string message, MarkazorGitHubClientResultKind? kind = null, int attemptCount = 1, bool retryable = false)
    {
        return new MarkazorBatchPublishResult(false, [], null, message, kind, attemptCount, retryable);
    }

    private static string Describe<T>(MarkazorGitHubClientResult<T> result)
    {
        return result.Kind switch
        {
            MarkazorGitHubClientResultKind.Conflict => DescribeConflict(),
            MarkazorGitHubClientResultKind.NotFound => "The file was not found on GitHub.",
            MarkazorGitHubClientResultKind.Unauthorized => "GitHub authorization is required.",
            MarkazorGitHubClientResultKind.Forbidden => "The GitHub authorization does not have permission for this operation.",
            _ => string.IsNullOrWhiteSpace(result.Message) ? "GitHub request failed." : result.Message,
        };
    }

    private static string DescribeConflict()
    {
        return "GitHub rejected this revision. Review the current file before continuing.";
    }
    private static IReadOnlyList<MarkazorEditorAsset> GetReferencedAssets(
        string markdown,
        IReadOnlyList<MarkazorEditorAsset>? assets)
    {
        if (assets is null || assets.Count == 0)
        {
            return [];
        }

        return [.. assets.Where(asset => markdown.Contains(asset.MarkdownPath, StringComparison.Ordinal)).DistinctBy(static asset => asset.RepositoryPath, StringComparer.Ordinal),];
    }

    private static bool IsAssetPathAllowed(string normalizedPath)
    {
        return normalizedPath.Length > MarkazorRepositoryPaths.AssetsRoot.Length && normalizedPath.StartsWith(MarkazorRepositoryPaths.AssetsRoot, StringComparison.Ordinal);
    }
}
