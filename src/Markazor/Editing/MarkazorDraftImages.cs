using Markazor.Core.GitHub;
using Markazor.Core.Setup;
using Markazor.Content;

namespace Markazor.Editing;

internal sealed class MarkazorDraftImages(string markdown)
{
    private readonly Dictionary<string, string> stored = new(StringComparer.Ordinal);

    public string Markdown { get; private set; } = markdown;

    public List<MarkazorEditorAsset> Uploads { get; } = [];

    public bool HasImages => stored.Count != 0 || Uploads.Count != 0;

    public string? Error { get; private set; }

    public static async Task<MarkazorDraftImages> PrepareAsync(
        IMarkazorMarkdownImages images, string markdown, bool draft, IReadOnlyList<MarkazorEditorAsset>? assets,
        CancellationToken cancellationToken)
    {
        MarkazorDraftImages plan = new(markdown);
        if (assets is not { Count: > 0 } && !markdown.Contains(MarkazorRepositoryPaths.DraftAssetsRoot, StringComparison.Ordinal))
        {
            return plan;
        }

        string body = MarkdownContent.StripFrontMatter(markdown);
        string[] urls = await images.GetUrlsAsync(body, cancellationToken).ConfigureAwait(false);
        Dictionary<string, string> replacements = new(StringComparer.Ordinal);
        HashSet<string> queued = new(StringComparer.Ordinal);
        foreach (string url in urls)
        {
            MarkazorEditorAsset? pending = assets?.FirstOrDefault(asset => asset.MarkdownPath == url);
            string? source = GetDraftPath(url);
            if (pending is null && source is null)
            {
                continue;
            }

            string path = pending?.RepositoryPath ?? source!;
            string root = path.StartsWith(MarkazorRepositoryPaths.DraftAssetsRoot, StringComparison.Ordinal)
                ? MarkazorRepositoryPaths.DraftAssetsRoot : MarkazorRepositoryPaths.AssetsRoot;
            if (!path.StartsWith(root, StringComparison.Ordinal) || !ValidFileName(path[root.Length..])
                || (url != "../" + path && url != "/" + path))
            {
                plan.Error = $"Invalid Studio image path '{path}'. Use an image directly under {root}.";
                return plan;
            }

            string destination = (draft ? MarkazorRepositoryPaths.DraftAssetsRoot : MarkazorRepositoryPaths.AssetsRoot) + path[root.Length..];
            if (path != destination)
            {
                replacements[url] = "../" + destination;
            }

            if (pending is not null)
            {
                if (pending.Content.Length is 0 or > MarkazorEditorAsset.MaxBytes)
                {
                    plan.Error = $"Image '{path}' is empty or exceeds the 8 MB limit.";
                    return plan;
                }

                if (queued.Add(destination))
                {
                    plan.Uploads.Add(pending with { RepositoryPath = destination });
                }
            }
            else
            {
                plan.stored[path] = destination;
            }
        }

        if (replacements.Count > 0)
        {
            string rewritten = await images.RewriteAsync(body, replacements, cancellationToken).ConfigureAwait(false);
            plan.Markdown = markdown[..^body.Length] + rewritten;
        }

        return plan;
    }

    public string? IncludeStoredImages(
        Dictionary<string, MarkazorGitHubTreeEntry> entries, List<MarkazorGitHubTreeFileChange> changes)
    {
        foreach ((string source, string destination) in stored)
        {
            if (!entries.TryGetValue(source, out MarkazorGitHubTreeEntry? image)
                || image.Type != "blob" || string.IsNullOrWhiteSpace(image.Sha))
            {
                return $"Draft image '{source}' is missing. Restore the image or remove the reference.";
            }

            if (entries.TryGetValue(destination, out MarkazorGitHubTreeEntry? existing))
            {
                if (existing.Type != "blob" || existing.Sha != image.Sha)
                {
                    return $"A different file already exists at '{destination}'. The image was not replaced.";
                }

                continue;
            }

            // Reuse the blob and retain its draft path for other drafts that share it.
            changes.Add(MarkazorGitHubTreeFileChange.UpsertBlob(destination, image.Sha));
            entries.Add(destination, image with { Path = destination });
        }

        return null;
    }

    internal static string? GetDraftPath(string url)
    {
        if (url.StartsWith("../" + MarkazorRepositoryPaths.DraftAssetsRoot, StringComparison.Ordinal))
        {
            return url[3..];
        }

        return url.StartsWith("/" + MarkazorRepositoryPaths.DraftAssetsRoot, StringComparison.Ordinal) ? url[1..] : null;
    }

    internal static bool ValidFileName(string name)
    {
        return name.Length is > 4 and <= 120
            && name.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
            && MarkazorEditorAsset.GetContentType(name) != "application/octet-stream";
    }
}
