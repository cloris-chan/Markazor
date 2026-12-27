namespace Markazor.Content;

public sealed class PublishedArticleValidator
{
    private readonly Dictionary<string, string> routes = new(StringComparer.OrdinalIgnoreCase);

    public string? ValidateAndAdd(ArticleMeta article)
    {
        ArgumentNullException.ThrowIfNull(article);
        if (article.IsDraft)
        {
            return $"Published content '{article.RelativePath}' declares draft: true. Move it to drafts/.";
        }

        string? error = ValidateFields(article.RelativePath, article.Slug, article.Category, article.Tags);
        if (error is not null)
        {
            return error;
        }

        return routes.TryAdd(article.Route, article.RelativePath) ? null
            : $"Duplicate published route '{article.Route}' in '{article.RelativePath}' and '{routes[article.Route]}'.";
    }

    public static string? ValidateFields(string path, string slug, string? category, IReadOnlyList<string> tags)
    {
        ArgumentNullException.ThrowIfNull(slug);
        ArgumentNullException.ThrowIfNull(tags);
        if (SegmentError(slug, "slug", path) is { } invalidSlug)
        {
            return invalidSlug;
        }

        if (category is { Length: > 0 } && SegmentError(category, "category", path) is { } invalidCategory)
        {
            return invalidCategory;
        }

        foreach (string tag in tags)
        {
            if (SegmentError(tag, "tag", path) is { } invalidTag)
            {
                return invalidTag;
            }
        }

        return null;
    }

    private static string? SegmentError(string value, string name, string file)
    {
        string stem = value.Split('.')[0];
        bool reserved = stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)
            || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && stem[3] is >= '1' and <= '9');
        if (string.IsNullOrWhiteSpace(value) || value.Length > 120 || value is "." or ".." || value.EndsWith('.') || value.EndsWith(' ')
            || reserved || value.Equals("index.html", StringComparison.OrdinalIgnoreCase)
            || value.Any(static character => char.IsControl(character) || character is '/' or '\\' or ':' or '<' or '>' or '"' or '|' or '?' or '*'))
        {
            return $"The {name} '{value}' in '{file}' must be a portable path segment (1–120 characters), without slashes, reserved file names, trailing dots/spaces or file-system punctuation.";
        }

        return null;
    }
}
