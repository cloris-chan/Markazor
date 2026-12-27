namespace Markazor.Editing;

public interface IMarkazorMarkdownImages
{
    ValueTask<string[]> GetUrlsAsync(string body, CancellationToken cancellationToken = default);

    ValueTask<string> RewriteAsync(string body, IReadOnlyDictionary<string, string> replacements, CancellationToken cancellationToken = default);
}
