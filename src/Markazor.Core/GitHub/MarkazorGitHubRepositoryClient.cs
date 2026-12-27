using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Markazor.Core.Configuration;
using Markazor.Core.Security;
using Markazor.Core.Serialization;
using Markazor.Core.Setup;

namespace Markazor.Core.GitHub;

public sealed class MarkazorGitHubRepositoryClient(HttpClient httpClient, MarkazorApiOptions options)
{
    private const string GitHubApiVersion = "2026-03-10";
    private static readonly Uri DefaultApiBaseUri = new("https://api.github.com/");
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public Task<MarkazorGitHubClientResult<GitHubUserResponse>> GetAuthenticatedUserAsync(
        string accessToken, CancellationToken cancellationToken = default) =>
        SendAsync(CreateRequest(HttpMethod.Get, "user", accessToken),
            MarkazorCoreJsonSerializerContext.Default.GitHubUserResponse, cancellationToken);

    public Task<MarkazorGitHubClientResult<GitHubWorkflowRunsResponse>> GetPushRunsAsync(
        string commitSha, string branch, string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commitSha);
        string filter = $"event=push&branch={Uri.EscapeDataString(NormalizeBranch(branch))}&head_sha={Uri.EscapeDataString(commitSha)}&per_page=100";
        return SendAsync(CreateRequest(HttpMethod.Get, BuildRepositoryUri($"actions/runs?{filter}"), accessToken),
            MarkazorCoreJsonSerializerContext.Default.GitHubWorkflowRunsResponse, cancellationToken);
    }

    public async Task<MarkazorGitHubClientResult<MarkazorGitHubRepository>> GetRepositoryAsync(
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        MarkazorGitHubClientResult<GitHubRepositoryResponse> result = await SendAsync(
            CreateRequest(HttpMethod.Get, BuildRepositoryUri(string.Empty), accessToken),
            MarkazorCoreJsonSerializerContext.Default.GitHubRepositoryResponse,
            cancellationToken).ConfigureAwait(false);

        return MapResult(result, static response => new MarkazorGitHubRepository(response.Name, response.FullName, response.DefaultBranch, response.IsPrivate, response.Permissions?.Pull == true, response.Permissions?.Push == true));
    }

    public async Task<MarkazorGitHubClientResult<MarkazorGitHubBlob>> ReadBlobAsync(string blobSha, string accessToken, CancellationToken cancellationToken = default)
    {
        MarkazorGitHubClientResult<GitHubBlobResponse> result = await GetBlobAsync(blobSha, accessToken, cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded || result.Value is not { } blob)
        {
            return new(result.Kind, null, result.StatusCode, result.Message);
        }

        return blob.Sha == blobSha
            ? DecodeText(blob.Sha, blob.Encoding, blob.Content, result.StatusCode)
            : new(MarkazorGitHubClientResultKind.Error, null, result.StatusCode, "GitHub returned a different file version.");
    }

    public async Task<MarkazorGitHubClientResult<byte[]>> ReadBlobBytesAsync(
        string blobSha, string accessToken, int maxBytes, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        MarkazorGitHubClientResult<GitHubBlobResponse> result = await GetBlobAsync(blobSha, accessToken, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded || result.Value is not { } blob)
        {
            return new(result.Kind, null, result.StatusCode, result.Message);
        }

        if (blob.Sha != blobSha || blob.Content is null || !string.Equals(blob.Encoding, "base64", StringComparison.OrdinalIgnoreCase))
        {
            return new(MarkazorGitHubClientResultKind.Error, null, result.StatusCode, "Unexpected GitHub blob response.");
        }

        string encoded = RemoveWhitespace(blob.Content);
        if (encoded.Length > ((long)maxBytes + 2) / 3 * 4)
        {
            return new(MarkazorGitHubClientResultKind.Error, null, result.StatusCode, "The image exceeds the size limit.");
        }

        try
        {
            byte[] content = Convert.FromBase64String(encoded);
            return content.Length <= maxBytes
                ? new(MarkazorGitHubClientResultKind.Success, content, result.StatusCode, null)
                : new(MarkazorGitHubClientResultKind.Error, null, result.StatusCode, "The image exceeds the size limit.");
        }
        catch (FormatException)
        {
            return new(MarkazorGitHubClientResultKind.Error, null, result.StatusCode, "The image content is not valid base64.");
        }
    }

    private Task<MarkazorGitHubClientResult<GitHubBlobResponse>> GetBlobAsync(
        string blobSha, string accessToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blobSha);
        return SendAsync(CreateRequest(HttpMethod.Get, BuildRepositoryUri($"git/blobs/{Uri.EscapeDataString(blobSha)}"), accessToken),
            MarkazorCoreJsonSerializerContext.Default.GitHubBlobResponse, cancellationToken);
    }

    public async Task<MarkazorGitHubClientResult<MarkazorGitHubBlob>> CreateBlobAsync(ReadOnlyMemory<byte> content, string accessToken, CancellationToken cancellationToken = default)
    {
        GitHubCreateBlobRequest payload = new()
        {
            Content = Convert.ToBase64String(content.Span),
            Encoding = "base64",
        };

        using HttpRequestMessage request = CreateRequest(HttpMethod.Post, BuildRepositoryUri("git/blobs"), accessToken);
        request.Content = CreateJsonContent(payload, MarkazorCoreJsonSerializerContext.Default.GitHubCreateBlobRequest);

        MarkazorGitHubClientResult<GitHubBlobResponse> result = await SendAsync(request, MarkazorCoreJsonSerializerContext.Default.GitHubBlobResponse, cancellationToken).ConfigureAwait(false);

        return MapResult(result, static response => new MarkazorGitHubBlob(response.Sha, string.Empty, string.Empty, string.Empty));
    }

    public async Task<MarkazorGitHubClientResult<MarkazorGitHubContentFile>> ReadFileAsync(string relativePath, string accessToken, string? reference = null, CancellationToken cancellationToken = default)
    {
        string normalizedPath = ContentPathPolicy.NormalizeGitHubPath(relativePath);
        string requestUri = BuildRepositoryUri($"contents/{EscapePath(normalizedPath)}?ref={Uri.EscapeDataString(NormalizeBranch(reference))}");

        MarkazorGitHubClientResult<GitHubContentFileResponse> result = await SendAsync(CreateRequest(HttpMethod.Get, requestUri, accessToken), MarkazorCoreJsonSerializerContext.Default.GitHubContentFileResponse, cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded || result.Value is not { } file)
        {
            return new(result.Kind, null, result.StatusCode, result.Message);
        }

        if (file.Path != normalizedPath || string.IsNullOrWhiteSpace(file.Sha))
        {
            return new(MarkazorGitHubClientResultKind.Error, null, result.StatusCode, "GitHub did not confirm the file path and version.");
        }

        // The Contents API can omit larger files. Fetch the exact blob rather
        // than presenting the empty placeholder as a version ready to edit.
        MarkazorGitHubClientResult<MarkazorGitHubBlob> text = file.Encoding == "none"
            ? await ReadBlobAsync(file.Sha, accessToken, cancellationToken).ConfigureAwait(false)
            : DecodeText(file.Sha, file.Encoding, file.Content, result.StatusCode);
        return MapResult(text, blob => new MarkazorGitHubContentFile(
            file.Path, blob.Sha, blob.Encoding, blob.EncodedContent, blob.ContentText));
    }

    public Task<MarkazorGitHubClientResult<MarkazorGitHubContentMutationResult>> CreateFileAsync(string relativePath, string content, string message, string accessToken, string? branch = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        return PutFileAsync(relativePath, content, message, null, accessToken, branch, cancellationToken);
    }

    public Task<MarkazorGitHubClientResult<MarkazorGitHubContentMutationResult>> CreateSettingsFileAsync(string content, string message, string accessToken, string? branch = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        return PutRootSettingsFileAsync(content, message, null, accessToken, branch, cancellationToken);
    }

    public Task<MarkazorGitHubClientResult<MarkazorGitHubContentMutationResult>> UpdateFileAsync(string relativePath, string content, string message, string sha, string accessToken, string? branch = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(sha);

        return PutFileAsync(relativePath, content, message, sha, accessToken, branch, cancellationToken);
    }

    public Task<MarkazorGitHubClientResult<MarkazorGitHubContentMutationResult>> UpdateSettingsFileAsync(string content, string message, string sha, string accessToken, string? branch = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(sha);

        return PutRootSettingsFileAsync(content, message, sha, accessToken, branch, cancellationToken);
    }

    public async Task<MarkazorGitHubClientResult<MarkazorGitHubContentMutationResult>> DeleteFileAsync(
        string relativePath, string message, string sha, string accessToken, string? branch = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(sha);

        string normalizedPath = ContentPathPolicy.EnsureRepositoryWriteAllowed(relativePath);
        GitHubContentsDeleteRequest payload = new()
        {
            Message = message,
            Sha = sha,
            Branch = NormalizeBranch(branch),
        };

        using HttpRequestMessage request = CreateRequest(HttpMethod.Delete, BuildRepositoryUri($"contents/{EscapePath(normalizedPath)}"), accessToken);
        request.Content = CreateJsonContent(payload, MarkazorCoreJsonSerializerContext.Default.GitHubContentsDeleteRequest);

        MarkazorGitHubClientResult<GitHubContentsWriteResponse> result = await SendAsync(
            request,
            MarkazorCoreJsonSerializerContext.Default.GitHubContentsWriteResponse,
            cancellationToken).ConfigureAwait(false);

        return MapResult(result, MapContentMutation);
    }

    public async Task<MarkazorGitHubClientResult<MarkazorGitHubRef>> GetBranchRefAsync(string? branch, string accessToken, CancellationToken cancellationToken = default)
    {
        string requestUri = BuildRepositoryUri($"git/ref/heads/{EscapePath(NormalizeBranch(branch))}");

        MarkazorGitHubClientResult<GitHubRefResponse> result = await SendAsync(CreateRequest(HttpMethod.Get, requestUri, accessToken), MarkazorCoreJsonSerializerContext.Default.GitHubRefResponse, cancellationToken).ConfigureAwait(false);

        return MapResult(result, MapRef);
    }

    public async Task<MarkazorGitHubClientResult<MarkazorGitHubTree>> GetTreeAsync(string treeSha, string accessToken, bool recursive = true, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(treeSha);

        string recursiveQuery = recursive ? "?recursive=1" : string.Empty;
        string requestUri = BuildRepositoryUri($"git/trees/{Uri.EscapeDataString(treeSha)}{recursiveQuery}");

        MarkazorGitHubClientResult<GitHubTreeResponse> result = await SendAsync(CreateRequest(HttpMethod.Get, requestUri, accessToken), MarkazorCoreJsonSerializerContext.Default.GitHubTreeResponse, cancellationToken).ConfigureAwait(false);

        return MapResult(result, MapTree);
    }

    public async Task<MarkazorGitHubClientResult<MarkazorGitHubCommit>> GetCommitAsync(string commitSha, string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commitSha);

        string requestUri = BuildRepositoryUri($"git/commits/{Uri.EscapeDataString(commitSha)}");

        MarkazorGitHubClientResult<GitHubCommitResponse> result = await SendAsync(CreateRequest(HttpMethod.Get, requestUri, accessToken), MarkazorCoreJsonSerializerContext.Default.GitHubCommitResponse, cancellationToken).ConfigureAwait(false);

        return MapResult(result, static response => new MarkazorGitHubCommit(response.Sha, response.Tree?.Sha ?? string.Empty));
    }

    public async Task<MarkazorGitHubClientResult<MarkazorGitHubTree>> CreateTreeAsync(string baseTreeSha, IReadOnlyCollection<MarkazorGitHubTreeFileChange> changes, string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseTreeSha);
        ArgumentNullException.ThrowIfNull(changes);

        List<GitHubCreateTreeEntryRequest> entries = new(changes.Count);
        foreach (MarkazorGitHubTreeFileChange change in changes)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(change.Path);
            ArgumentException.ThrowIfNullOrWhiteSpace(change.Mode);
            ArgumentException.ThrowIfNullOrWhiteSpace(change.Type);

            if (!change.Delete && string.IsNullOrWhiteSpace(change.Sha))
            {
                ArgumentNullException.ThrowIfNull(change.Content);
            }

            entries.Add(new GitHubCreateTreeEntryRequest
            {
                Path = ContentPathPolicy.EnsureRepositoryWriteAllowed(change.Path),
                Mode = change.Mode,
                Type = change.Type,
                Content = change.Content,
                Sha = change.Sha,
                Delete = change.Delete,
            });
        }

        GitHubCreateTreeRequest payload = new()
        {
            BaseTreeSha = baseTreeSha,
            Tree = [.. entries],
        };

        using HttpRequestMessage request = CreateRequest(HttpMethod.Post, BuildRepositoryUri("git/trees"), accessToken);
        request.Content = CreateJsonContent(payload, MarkazorCoreJsonSerializerContext.Default.GitHubCreateTreeRequest);

        MarkazorGitHubClientResult<GitHubTreeResponse> result = await SendAsync(request, MarkazorCoreJsonSerializerContext.Default.GitHubTreeResponse, cancellationToken).ConfigureAwait(false);

        return MapResult(result, MapTree);
    }

    public async Task<MarkazorGitHubClientResult<MarkazorGitHubCommit>> CreateCommitAsync(string message, string treeSha, string parentCommitSha, string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(treeSha);
        ArgumentException.ThrowIfNullOrWhiteSpace(parentCommitSha);

        GitHubCreateCommitRequest payload = new()
        {
            Message = message,
            Tree = treeSha,
            Parents = [parentCommitSha],
        };

        using HttpRequestMessage request = CreateRequest(HttpMethod.Post, BuildRepositoryUri("git/commits"), accessToken);
        request.Content = CreateJsonContent(payload, MarkazorCoreJsonSerializerContext.Default.GitHubCreateCommitRequest);

        MarkazorGitHubClientResult<GitHubCreateCommitResponse> result = await SendAsync(request, MarkazorCoreJsonSerializerContext.Default.GitHubCreateCommitResponse, cancellationToken).ConfigureAwait(false);

        return MapResult(result, static response => new MarkazorGitHubCommit(response.Sha));
    }

    public async Task<MarkazorGitHubClientResult<MarkazorGitHubRef>> UpdateBranchRefAsync(string? branch, string commitSha, string accessToken, bool force = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commitSha);

        GitHubUpdateRefRequest payload = new()
        {
            Sha = commitSha,
            Force = force,
        };

        using HttpRequestMessage request = CreateRequest(HttpMethod.Patch, BuildRepositoryUri($"git/refs/heads/{EscapePath(NormalizeBranch(branch))}"), accessToken);
        request.Content = CreateJsonContent(payload, MarkazorCoreJsonSerializerContext.Default.GitHubUpdateRefRequest);

        MarkazorGitHubClientResult<GitHubRefResponse> result = await SendAsync(request, MarkazorCoreJsonSerializerContext.Default.GitHubRefResponse, cancellationToken).ConfigureAwait(false);

        return MapResult(result, MapRef);
    }

    private async Task<MarkazorGitHubClientResult<MarkazorGitHubContentMutationResult>> PutFileAsync(string relativePath, string content, string message, string? sha, string accessToken, string? branch, CancellationToken cancellationToken)
    {
        string normalizedPath = ContentPathPolicy.EnsureRepositoryWriteAllowed(relativePath);
        GitHubContentsWriteRequest payload = new()
        {
            Message = message,
            Content = Convert.ToBase64String(Encoding.UTF8.GetBytes(content)),
            Branch = NormalizeBranch(branch),
            Sha = sha,
        };

        using HttpRequestMessage request = CreateRequest(HttpMethod.Put, BuildRepositoryUri($"contents/{EscapePath(normalizedPath)}"), accessToken);
        request.Content = CreateJsonContent(payload, MarkazorCoreJsonSerializerContext.Default.GitHubContentsWriteRequest);

        MarkazorGitHubClientResult<GitHubContentsWriteResponse> result = await SendAsync(request, MarkazorCoreJsonSerializerContext.Default.GitHubContentsWriteResponse, cancellationToken).ConfigureAwait(false);

        return MapResult(result, MapContentMutation);
    }

    private Task<MarkazorGitHubClientResult<MarkazorGitHubContentMutationResult>> PutRootSettingsFileAsync(string content, string message, string? sha, string accessToken, string? branch, CancellationToken cancellationToken)
    {
        return PutFileAsync(MarkazorRepositoryPaths.SettingsPath, content, message, sha, accessToken, branch, cancellationToken);
    }

    private static MarkazorGitHubClientResult<MarkazorGitHubBlob> DecodeText(
        string sha, string encoding, string? content, HttpStatusCode status)
    {
        if (content is not null && string.Equals(encoding, "utf-8", StringComparison.OrdinalIgnoreCase))
        {
            return new(MarkazorGitHubClientResultKind.Success, new(sha, encoding, content, content), status, null);
        }

        if (content is null || !string.Equals(encoding, "base64", StringComparison.OrdinalIgnoreCase))
        {
            return new(MarkazorGitHubClientResultKind.Error, null, status, "GitHub returned no readable file content.");
        }

        try
        {
            string encoded = RemoveWhitespace(content);
            string text = StrictUtf8.GetString(Convert.FromBase64String(encoded));
            return new(MarkazorGitHubClientResultKind.Success, new(sha, encoding, encoded, text), status, null);
        }
        catch (Exception ex) when (ex is FormatException or DecoderFallbackException)
        {
            return new(MarkazorGitHubClientResultKind.Error, null, status, "The GitHub file could not be decoded as UTF-8 text.");
        }
    }

    private static MarkazorGitHubContentMutationResult MapContentMutation(GitHubContentsWriteResponse response)
    {
        return new MarkazorGitHubContentMutationResult(response.Content?.Path ?? string.Empty, response.Content?.Sha ?? string.Empty, response.Commit?.Sha ?? string.Empty);
    }

    private static MarkazorGitHubRef MapRef(GitHubRefResponse response)
    {
        return new MarkazorGitHubRef(response.Name, response.Target?.Sha ?? string.Empty, response.Target?.Type ?? string.Empty);
    }

    private static MarkazorGitHubTree MapTree(GitHubTreeResponse response)
    {
        MarkazorGitHubTreeEntry[] entries = [.. response.Tree.Select(static entry => new MarkazorGitHubTreeEntry(entry.Path, entry.Mode, entry.Type, entry.Sha))];

        return new MarkazorGitHubTree(response.Sha, entries, response.Truncated);
    }

    private static MarkazorGitHubClientResult<TTarget> MapResult<TSource, TTarget>(MarkazorGitHubClientResult<TSource> result, Func<TSource, TTarget> map)
    {
        if (!result.Succeeded || result.Value is null)
        {
            return new MarkazorGitHubClientResult<TTarget>(result.Kind, default, result.StatusCode, result.Message);
        }

        return new MarkazorGitHubClientResult<TTarget>(MarkazorGitHubClientResultKind.Success, map(result.Value), result.StatusCode, null);
    }

    private async Task<MarkazorGitHubClientResult<TResponse>> SendAsync<TResponse>(HttpRequestMessage request, JsonTypeInfo<TResponse> responseTypeInfo, CancellationToken cancellationToken)
    {
        EnsureConfigured();

        using (request)
        using (HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false))
        {
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new MarkazorGitHubClientResult<TResponse>(MarkazorGitHubClientResultKind.Unauthorized, default, response.StatusCode, body);
            }

            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                return new MarkazorGitHubClientResult<TResponse>(MarkazorGitHubClientResultKind.Forbidden, default, response.StatusCode, body);
            }

            if (response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity)
            {
                return new MarkazorGitHubClientResult<TResponse>(MarkazorGitHubClientResultKind.Conflict, default, response.StatusCode, body);
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new MarkazorGitHubClientResult<TResponse>(MarkazorGitHubClientResultKind.NotFound, default, response.StatusCode, body);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new MarkazorGitHubClientResult<TResponse>(MarkazorGitHubClientResultKind.Error, default, response.StatusCode, body);
            }

            try
            {
                TResponse? payload = JsonSerializer.Deserialize(body, responseTypeInfo);
                return payload is null
                    ? new(MarkazorGitHubClientResultKind.Error, default, response.StatusCode, "GitHub returned an empty response.")
                    : new(MarkazorGitHubClientResultKind.Success, payload, response.StatusCode, null);
            }
            catch (JsonException)
            {
                return new(MarkazorGitHubClientResultKind.Error, default, response.StatusCode, "GitHub returned an unreadable response.");
            }
        }
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string requestUri, string accessToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);

        HttpRequestMessage request = new(method, new Uri(GetApiBaseUri(), requestUri));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", GitHubApiVersion);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Markazor", "0.1"));

        return request;
    }

    private static StringContent CreateJsonContent<TValue>(TValue value, JsonTypeInfo<TValue> typeInfo)
    {
        return new StringContent(JsonSerializer.Serialize(value, typeInfo), Encoding.UTF8, "application/json");
    }

    private string BuildRepositoryUri(string suffix)
    {
        string repositoryUri = $"repos/{Uri.EscapeDataString(options.RepositoryOwner)}/{Uri.EscapeDataString(options.RepositoryName)}";

        return string.IsNullOrEmpty(suffix) ? repositoryUri : $"{repositoryUri}/{suffix}";
    }

    private string NormalizeBranch(string? branch)
    {
        string normalizedBranch = string.IsNullOrWhiteSpace(branch) ? options.DefaultBranch : branch;
        const string headsPrefix = "refs/heads/";

        if (normalizedBranch.StartsWith(headsPrefix, StringComparison.Ordinal))
        {
            normalizedBranch = normalizedBranch[headsPrefix.Length..];
        }

        return ContentPathPolicy.NormalizeGitHubPath(normalizedBranch);
    }

    private Uri GetApiBaseUri()
    {
        return options.GitHubApiBaseUri ?? DefaultApiBaseUri;
    }

    private void EnsureConfigured()
    {
        if (string.IsNullOrWhiteSpace(options.RepositoryOwner))
        {
            throw new InvalidOperationException("Repository owner is not configured.");
        }

        if (string.IsNullOrWhiteSpace(options.RepositoryName))
        {
            throw new InvalidOperationException("Repository name is not configured.");
        }
    }

    private static string EscapePath(string path)
    {
        return string.Join('/', path.Split('/').Select(static segment => Uri.EscapeDataString(segment)));
    }

    private static string RemoveWhitespace(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        StringBuilder builder = new(value.Length);
        foreach (char character in value)
        {
            if (!char.IsWhiteSpace(character))
            {
                builder.Append(character);
            }
        }

        return builder.ToString();
    }
}
