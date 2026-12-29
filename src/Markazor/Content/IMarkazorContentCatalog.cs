namespace Markazor.Content;

public interface IMarkazorContentCatalog
{
    IReadOnlyList<MarkazorContentEntry> Entries { get; }

    bool IsBuildIndexFallback { get; }

    string? Warning { get; }

    Task<IReadOnlyList<MarkazorContentEntry>> RefreshAsync(CancellationToken cancellationToken = default);

    /// <summary>Refreshes from the confirmed write. Catalogs without revision support use their normal refresh.</summary>
    Task<IReadOnlyList<MarkazorContentEntry>> RefreshAtCommitAsync(string commitSha, CancellationToken cancellationToken = default) =>
        RefreshAsync(cancellationToken);

    void UpsertDocument(string path, string markdown, string? sha);

    void Remove(string path);
}
