using System.Text.Json.Serialization;

namespace Markazor.Editing;

internal sealed record MarkazorRecoveryEntry(
    string Id, int Revision, string Path, string Title, DateTimeOffset SavedAtUtc, int MissingImages);

internal sealed record MarkazorRecoverySnapshot(
    string Path, string? Sha, bool IsNew, string Body,
    string Title, string Slug, string Summary, DateTime PublishedAt, string Tags, string Category,
    string[] AdditionalFrontMatterLines, string[] PendingImages);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(MarkazorRecoveryEntry[]))]
[JsonSerializable(typeof(MarkazorRecoverySnapshot))]
internal sealed partial class MarkazorRecoveryJsonContext : JsonSerializerContext;
