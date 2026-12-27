using Microsoft.JSInterop;

namespace Markazor.Editing;

public sealed class MarkazorMarkdownImages(IJSRuntime javaScript) : IMarkazorMarkdownImages
{
    public async ValueTask<string[]> GetUrlsAsync(string body, CancellationToken cancellationToken = default)
    {
        IJSObjectReference editor = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (editor.ConfigureAwait(false))
        {
            return await editor.InvokeAsync<string[]>("getImageUrls", cancellationToken, body).ConfigureAwait(false);
        }
    }

    public async ValueTask<string> RewriteAsync(string body, IReadOnlyDictionary<string, string> replacements,
        CancellationToken cancellationToken = default)
    {
        IJSObjectReference editor = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (editor.ConfigureAwait(false))
        {
            return await editor.InvokeAsync<string>("rewriteImageUrls", cancellationToken, body, replacements).ConfigureAwait(false);
        }
    }

    private ValueTask<IJSObjectReference> OpenAsync(CancellationToken cancellationToken) =>
        javaScript.InvokeAsync<IJSObjectReference>("import", cancellationToken, "./_content/Markazor/markazor-markdown-editor.js");
}
