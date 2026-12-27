using Markazor.Core.Setup;

namespace Markazor.Content;

public sealed record MarkazorContentEntry(ArticleMeta Article, string? Sha, bool ExistsOnGitHub)
{
    internal MarkazorRepositoryStatus? VerifiedFor { get; init; }

    public string RelativePath => Article.RelativePath;

    public string Title => Article.Title;

    public bool IsDraft => RelativePath.StartsWith(MarkazorRepositoryPaths.DraftsRoot, StringComparison.Ordinal);
}
