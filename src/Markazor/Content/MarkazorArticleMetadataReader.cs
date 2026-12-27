using Markazor.Client;
using Markazor.Core.GitHub;
using Markazor.Core.Setup;

namespace Markazor.Content;

internal sealed class MarkazorArticleMetadataReader(
    IMarkazorClientSession session, MarkazorRepositoryStatus target, IReadOnlyList<MarkazorContentEntry> entries)
{
    private readonly MarkazorRepositorySettings repository = target.ToRepositorySettings();
    private readonly Dictionary<string, MarkazorContentEntry> verified = entries
        .Where(entry => entry.VerifiedFor == target && !string.IsNullOrWhiteSpace(entry.Sha))
        .ToDictionary(static entry => entry.RelativePath, StringComparer.Ordinal);

    public async Task<MarkazorContentEntry?> ReadAsync(MarkazorGitHubTreeEntry file, CancellationToken cancellationToken)
    {
        if (verified.TryGetValue(file.Path, out MarkazorContentEntry? previous) && previous.Sha == file.Sha)
        {
            return previous;
        }

        if (string.IsNullOrWhiteSpace(file.Sha))
        {
            return null;
        }

        MarkazorGitHubClientResult<MarkazorGitHubBlob> blob = await session.ExecuteGitHubAsync(
            (client, token, ct) => client.ReadBlobAsync(file.Sha, token, ct), repository, cancellationToken).ConfigureAwait(false);
        if (!blob.Succeeded || blob.Value is null || blob.Value.Sha != file.Sha)
        {
            return null;
        }

        return new MarkazorContentEntry(MarkdownContent.ParseArticleMeta(file.Path, blob.Value.ContentText), file.Sha, ExistsOnGitHub: true)
        {
            VerifiedFor = target,
        };
    }
}
