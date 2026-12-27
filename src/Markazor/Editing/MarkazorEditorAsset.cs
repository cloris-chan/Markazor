namespace Markazor.Editing;

public sealed record MarkazorEditorAsset(string RepositoryPath, string MarkdownPath, string ContentType, ReadOnlyMemory<byte> Content)
{
    internal const int MaxBytes = 8 * 1024 * 1024;

    internal static string GetContentType(string path) => Path.GetExtension(path).ToUpperInvariant() switch
    {
        ".PNG" => "image/png",
        ".JPG" or ".JPEG" => "image/jpeg",
        ".WEBP" => "image/webp",
        ".GIF" => "image/gif",
        _ => "application/octet-stream",
    };
}
