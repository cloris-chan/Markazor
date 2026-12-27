using System.Globalization;
using System.Text.Json;
using Markazor.Client;
using Markazor.Content;
using Markazor.Core.GitHub;
using Markazor.Core.Setup;
using Markazor.Editing;
using Microsoft.JSInterop;

namespace Markazor.Components;

public partial class StudioWriterPanel
{
    private IJSObjectReference? recoveryModule;
    private MarkazorRecoveryStore? recoveryStore;
    private MarkazorLocalDraft? localDraft;
    private MarkazorRecoveryEntry[] availableCopies = [];
    private readonly HashSet<string> missingImages = new(StringComparer.Ordinal);
    private string? storageWarning;
    private string? savedLocally;
    private int editVersion;
    private bool recovered;
    private bool disposed;

    private bool AccountChanged => localDraft is not null && localDraft.Scope != recoveryStore?.Scope;

    private bool IsCurrentEdit(MarkazorLocalDraft draft, int version) =>
        !disposed && draft == localDraft && version == editVersion && !DocumentTargetChanged;

    private async Task OpenRecoveryAsync()
    {
        availableCopies = [];
        storageWarning = null;
        recoveryStore = null;
        if (diagnostics?.Ready != true || status?.Repository is not { } target)
        {
            return;
        }

        try
        {
            recoveryModule ??= await JavaScript.InvokeAsync<IJSObjectReference>(
                "import", "./_content/Markazor/markazor-draft-recovery.js").ConfigureAwait(false);
            if (recoveryModule is null)
            {
                return;
            }

            string account = "preview";
            if (!isLocalPreview)
            {
                MarkazorGitHubClientResult<GitHubUserResponse> user = await Session.ExecuteGitHubAsync(
                    static (client, token, ct) => client.GetAuthenticatedUserAsync(token, ct),
                    target.ToRepositorySettings()).ConfigureAwait(false);
                if (!user.Succeeded || user.Value is not { Id: > 0 } identity)
                {
                    storageWarning = "Local recovery is paused. Refresh to verify your GitHub account.";
                    return;
                }

                account = identity.Id.ToString(CultureInfo.InvariantCulture);
            }

            string scope = $"{account}\n{target.Owner}\n{target.Name}\n{target.DefaultBranch}";
            recoveryStore = new(recoveryModule, scope);
            await RefreshCopiesAsync().ConfigureAwait(false);
            if (HasDocument && !DocumentTargetChanged)
            {
                localDraft ??= new(recoveryStore);
                if (IsDirty && savedLocally is null)
                {
                    QueueLocalSave();
                }
            }
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException or JsonException or HttpRequestException or TaskCanceledException)
        {
            storageWarning = "Local recovery is unavailable. Check browser storage and your GitHub connection, then refresh.";
        }
    }

    private async Task RefreshCopiesAsync()
    {
        if (recoveryStore is { } store)
        {
            MarkazorRecoveryEntry[] copies = await store.ListAsync().ConfigureAwait(false);
            availableCopies = [.. copies.Where(copy => localDraft?.Owns(copy) != true)];
        }
    }

    private void QueueLocalSave()
    {
        savedLocally = null;
        editVersion++;
        if (localDraft is not null && !disposed && !DocumentTargetChanged)
        {
            _ = SaveAfterPauseAsync(localDraft, editVersion);
        }
    }

    private async Task SaveAfterPauseAsync(MarkazorLocalDraft draft, int version)
    {
        try
        {
            await Task.Delay(200, CancellationToken.None).ConfigureAwait(false);
            if (!IsCurrentEdit(draft, version))
            {
                return;
            }

            await InvokeAsync(async () =>
            {
                if (!IsCurrentEdit(draft, version))
                {
                    return;
                }

                if (!IsDirty)
                {
                    await draft.ClearAsync().ConfigureAwait(false);
                    if (IsCurrentEdit(draft, version))
                    {
                        storageWarning = null;
                        await InvokeAsync(StateHasChanged).ConfigureAwait(false);
                    }

                    return;
                }

                await RefreshImageReferencesAsync().ConfigureAwait(false);
                if (!IsCurrentEdit(draft, version))
                {
                    return;
                }

                MarkazorRecoverySnapshot snapshot = new(documentPath, sha, isNewDocument, BodyMarkdown,
                    metadata.Title, metadata.Slug, metadata.Summary, metadata.PublishedAt, metadata.Tags, metadata.Category,
                    [.. metadata.AdditionalFrontMatterLines],
                    [.. GetReferencedPendingAssets().Where(static a => a.RequiresUpload).Select(static a => a.RepositoryPath), .. missingImages]);
                string result = await draft.SaveAsync(version, snapshot).ConfigureAwait(false);
                if (!IsCurrentEdit(draft, version))
                {
                    return;
                }

                storageWarning = result switch
                {
                    "saved" => null,
                    "quota" => "Browser storage is full. The latest changes were not saved locally. Free space or save to GitHub.",
                    "missing" => "Text saved locally, but some pending images are missing. Insert them again before leaving.",
                    _ => "The local copy could not be updated. Keep this tab open and save to GitHub.",
                };
                savedLocally = result == "saved" ? "Saved in this browser" : null;
                await InvokeAsync(StateHasChanged).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException or JsonException or TaskCanceledException)
        {
            if (IsCurrentEdit(draft, version))
            {
                storageWarning = "Browser storage is unavailable. Your latest changes were not saved locally.";
                await InvokeAsync(StateHasChanged).ConfigureAwait(false);
            }
        }
    }

    private async Task EndLocalDraftAsync()
    {
        MarkazorLocalDraft? previous = localDraft;
        localDraft = null;
        recovered = false;
        savedLocally = null;
        missingImages.Clear();
        // Leaving an editor opened by another account or branch must not
        // delete the last saved copy belonging to that original target.
        if (previous is null || previous.Scope != recoveryStore?.Scope)
        {
            return;
        }

        try
        {
            await previous.ClearAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JSException or TaskCanceledException)
        {
            storageWarning = "Could not remove the old browser copy. Refresh to check your local drafts.";
        }
    }

    private Task DiscardCopyAsync(MarkazorRecoveryEntry copy) => RunOperationAsync(WriterOperation.OpeningArticle, async () =>
    {
        if (recoveryStore is not { } store || !await JavaScript.InvokeAsync<bool>(
            "confirm", $"Discard the browser copy of {copy.Path} and its pending images? GitHub will not change.").ConfigureAwait(false))
        {
            return;
        }

        if (!await store.RemoveAsync(copy.Id, copy.Revision).ConfigureAwait(false))
        {
            SetError("This browser copy changed in another tab. Review the latest version first.");
        }

        await RefreshCopiesAsync().ConfigureAwait(false);
    });

    private Task RestoreCopyAsync(MarkazorRecoveryEntry copy) => RunOperationAsync(WriterOperation.OpeningArticle, async () =>
    {
        if (recoveryStore is not { } store || !await ConfirmDiscardAsync().ConfigureAwait(false))
        {
            return;
        }

        try
        {
            MarkazorRecoverySnapshot? snapshot = await store.ReadAsync(copy).ConfigureAwait(false);
            if (snapshot is null)
            {
                SetError("This copy changed in another tab. Review the latest version first.");
                await RefreshCopiesAsync().ConfigureAwait(false);
                return;
            }

            if (!IsValidCopy(snapshot))
            {
                SetError("This browser copy is incomplete. It was not removed.");
                return;
            }

            MarkazorEditorDocument? remote = await CheckRecoveredVersionAsync(snapshot).ConfigureAwait(false);
            Dictionary<string, byte[]> images = new(StringComparer.Ordinal);
            foreach (string path in snapshot.PendingImages)
            {
                byte[]? content = await store.ReadImageAsync(copy, path).ConfigureAwait(false);
                if (content is { Length: > 0 and <= MarkazorEditorAsset.MaxBytes })
                {
                    images[path] = content;
                }
            }

            await ApplyDocumentAsync(remote ?? new(snapshot.Path, string.Empty, snapshot.Sha),
                snapshot.IsNew, restoring: true).ConfigureAwait(false);
            localDraft = new(store, copy);
            recovered = true;
            availableCopies = [.. availableCopies.Where(entry => entry.Id != copy.Id)];
            fileBrowserOpen = false;
            documentPath = snapshot.Path;
            sha = snapshot.Sha;
            BodyMarkdown = snapshot.Body;
            metadata = new()
            {
                Title = snapshot.Title,
                Slug = snapshot.Slug,
                Category = snapshot.Category,
                PublishedAt = snapshot.PublishedAt,
                IsDraft = snapshot.IsNew || IsDraftPath(documentPath),
                Tags = snapshot.Tags,
                Summary = snapshot.Summary,
                AdditionalFrontMatterLines = snapshot.AdditionalFrontMatterLines,
            };
            UpdateDraftDefaults();
            foreach (string path in snapshot.PendingImages)
            {
                if (images.TryGetValue(path, out byte[]? bytes))
                {
                    await RegisterImageAsync(path, CreateAssetMarkdownPath(path), MarkazorEditorAsset.GetContentType(path),
                        bytes, requiresUpload: true, documentKey).ConfigureAwait(false);
                }
                else
                {
                    missingImages.Add(path);
                }
            }

            if (metadata.IsDraft && !isLocalPreview)
            {
                await LoadDraftPreviewsAsync().ConfigureAwait(false);
            }

            await RefreshImageReferencesAsync().ConfigureAwait(false);
            if (remote is not null && remote.Sha != sha && !string.IsNullOrWhiteSpace(remote.Sha))
            {
                ShowWriteFailure(MarkazorGitHubClientResultKind.Conflict,
                    new(documentPath, CurrentMarkdown, remote.Markdown, remote.Sha),
                    "Local copy restored. GitHub changed this file. Compare both versions before saving.");
            }
            else if (!snapshot.IsNew && string.IsNullOrWhiteSpace(remote?.Sha))
            {
                ShowWriteFailure(MarkazorGitHubClientResultKind.NotFound, null,
                    "Local copy restored. The original file is missing or could not be verified on GitHub.");
            }
            else
            {
                SetSuccess("Restored the browser copy. Nothing was written to GitHub.");
            }
        }
        catch (Exception ex) when (ex is JSException or JsonException or TaskCanceledException)
        {
            SetError("Unable to read the complete browser copy. Check browser storage and try again.");
        }
    });

    private static bool IsValidCopy(MarkazorRecoverySnapshot snapshot)
    {
        if (snapshot is not { Path: not null, Body: not null, Slug: not null, Title: not null, Category: not null,
            Summary: not null, Tags: not null, AdditionalFrontMatterLines: not null, PendingImages: not null })
        {
            return false;
        }

        if (snapshot.IsNew && snapshot.Sha is not null)
        {
            return false;
        }

        if (!snapshot.IsNew && (string.IsNullOrWhiteSpace(snapshot.Sha)
            || NormalizePathOrEmpty(snapshot.Path) != snapshot.Path
            || !snapshot.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            || (!snapshot.Path.StartsWith(MarkazorRepositoryPaths.DraftsRoot, StringComparison.Ordinal)
                && !snapshot.Path.StartsWith(MarkazorRepositoryPaths.PostsRoot, StringComparison.Ordinal))))
        {
            return false;
        }

        return snapshot.PendingImages.All(static path => path is not null &&
            (path.StartsWith(MarkazorRepositoryPaths.DraftAssetsRoot, StringComparison.Ordinal)
                ? MarkazorDraftImages.ValidFileName(path[MarkazorRepositoryPaths.DraftAssetsRoot.Length..])
                : path.StartsWith(MarkazorRepositoryPaths.AssetsRoot, StringComparison.Ordinal)
                    && MarkazorDraftImages.ValidFileName(path[MarkazorRepositoryPaths.AssetsRoot.Length..])));
    }

    private async Task<MarkazorEditorDocument?> CheckRecoveredVersionAsync(MarkazorRecoverySnapshot snapshot)
    {
        if (snapshot.IsNew && !EditorEntries.Any(entry => entry.RelativePath == snapshot.Path))
        {
            return null;
        }

        if (isLocalPreview)
        {
            return MarkazorLocalPreview.TryCreateEditorDocument(snapshot.Path, out MarkazorEditorDocument document) ? document : null;
        }

        try
        {
            MarkazorEditorOperationResult<MarkazorEditorDocument> result = await Editor.LoadAsync(snapshot.Path).ConfigureAwait(false);
            return result.Succeeded ? result.Value : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    // An editor notification may already be in flight when the toolbar is disabled.
    // Keep its newer text and image data, even if the submitted file has moved.
    private async Task ApplyCommittedDocumentAsync(MarkazorEditorDocument document, int submittedVersion)
    {
        if (submittedVersion == editVersion)
        {
            MarkReferencedPendingAssetsUploaded(document.Path);
            await ApplyDocumentAsync(document, isNew: false, clearPendingAssets: false).ConfigureAwait(false);
            return;
        }

        if (document.Path == documentPath || isNewDocument && IsDraftPath(document.Path))
        {
            sha = document.Sha;
            isNewDocument = false;
            documentPath = document.Path;
            conflict = null;
            offerDraftCopy = false;
        }
        else
        {
            MakeDraftCopy();
        }

        recovered = true;
        QueueLocalSave();
        storageWarning = "The submitted version was saved. Your newer edits are still in the editor.";
    }
}
