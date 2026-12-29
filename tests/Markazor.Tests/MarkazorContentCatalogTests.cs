using System.Net;
using System.Text;
using Markazor.Core.Auth;
using Markazor.Core.Configuration;
using Markazor.Core.GitHub;
using Markazor.Core.Security;
using Markazor.Core.Setup;
using Markazor.Client;
using Markazor.Configuration;
using Markazor.Content;

namespace Markazor.Tests;

public sealed class MarkazorContentCatalogTests
{
    [Fact]
    public async Task GitHubTreeAndBlobMetadataSupersedeTheDeployedIndex()
    {
        using CatalogHandler handler = new(
            treeBody:
            """
            {
              "sha":"tree-1",
              "truncated":false,
              "tree":[
                {"path":"posts/hello.md","mode":"100644","type":"blob","sha":"hello-sha"},
                {"path":"posts/quick.md","mode":"100644","type":"blob","sha":"quick-sha"},
                {"path":"drafts/runtime.md","mode":"100644","type":"blob","sha":"runtime-sha"},
                {"path":"README.md","mode":"100644","type":"blob","sha":"readme-sha"}
              ]
            }
            """);
        using FakeSession session = new(handler);
        MarkazorOptions options = new()
        {
            Articles =
            [
                Article("hello", "Build title", "posts/hello.md", isDraft: false),
                Article("quick", "Build update", "posts/quick.md", isDraft: false),
                Article("deleted", "Deleted", "posts/deleted.md", isDraft: false),
            ],
        };
        MarkazorContentCatalog catalog = new(session, options);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IReadOnlyList<MarkazorContentEntry> entries = await catalog.RefreshAsync(cancellationToken);

        Assert.False(catalog.IsBuildIndexFallback);
        Assert.Null(catalog.Warning);
        Assert.Equal(3, entries.Count);
        Assert.Equal("GitHub hello-sha", entries.Single(entry => entry.RelativePath.EndsWith("hello.md", StringComparison.Ordinal)).Title);
        MarkazorContentEntry article = entries.Single(entry => entry.RelativePath.EndsWith("quick.md", StringComparison.Ordinal));
        Assert.Equal("GitHub quick-sha", article.Title);
        Assert.Equal(RoutePath("posts", "quick"), article.Article.Route);
        Assert.Equal("GitHub runtime-sha", entries.Single(entry => entry.RelativePath.EndsWith("runtime.md", StringComparison.Ordinal)).Title);
        Assert.Equal(3, handler.BlobCount);
        _ = await catalog.RefreshAsync(cancellationToken);
        Assert.Equal(3, handler.BlobCount);
        Assert.DoesNotContain(entries, entry => entry.RelativePath.EndsWith("deleted.md", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TruncatedTreePreservesPreviousEntriesAndSetsWarning()
    {
        using CatalogHandler handler = new(
            treeBody:
            """
            {"sha":"tree-1","truncated":true,"tree":[]}
            """);
        using FakeSession session = new(handler);
        MarkazorOptions options = new()
        {
            Articles = [Article("hello", "Build title", "posts/hello.md", isDraft: false)],
        };
        MarkazorContentCatalog catalog = new(session, options);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IReadOnlyList<MarkazorContentEntry> entries = await catalog.RefreshAsync(cancellationToken);

        Assert.True(catalog.IsBuildIndexFallback);
        Assert.Single(entries);
        Assert.Contains("truncated", catalog.Warning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SavedDocumentUpdatesRuntimeMetadataAndRemoveDropsIt()
    {
        using CatalogHandler handler = new();
        using FakeSession session = new(handler);
        MarkazorContentCatalog catalog = new(session, new MarkazorOptions());
        const string Markdown = """
            ---
            title: Runtime title
            draft: true
            ---

            Body
            """;

        catalog.UpsertDocument("drafts/runtime.md", Markdown, "sha-1");

        MarkazorContentEntry entry = Assert.Single(catalog.Entries);
        Assert.Equal("Runtime title", entry.Title);
        Assert.Equal("sha-1", entry.Sha);
        Assert.True(entry.IsDraft);

        catalog.Remove("drafts/runtime.md");

        Assert.Empty(catalog.Entries);
    }

    [Fact]
    public async Task RefreshKeepsSavedTitleOnlyForTheSameRepositoryPathAndBlob()
    {
        using CatalogHandler handler = new(RuntimeTree("sha-1"));
        using FakeSession session = new(handler);
        MarkazorContentCatalog catalog = new(session, new MarkazorOptions());
        CancellationToken ct = TestContext.Current.CancellationToken;
        catalog.UpsertDocument("drafts/runtime.md", "---\ntitle: Special Article Title\n---\nArticle", "sha-1");

        Assert.Equal("Special Article Title", Assert.Single(await catalog.RefreshAsync(ct)).Title);
        Assert.Equal(0, handler.BlobCount);
        handler.TreeBody = RuntimeTree("sha-2");
        Assert.Equal("GitHub sha-2", Assert.Single(await catalog.RefreshAsync(ct)).Title);
        Assert.Equal(1, handler.BlobCount);
        session.SetupStatus = session.SetupStatus! with { Repository = new("other", "repo", "preview") };
        _ = await catalog.RefreshAsync(ct);
        Assert.Equal(2, handler.BlobCount);

        handler.TreeBody = """{"sha":"tree-1","truncated":false,"tree":[]}""";
        Assert.Empty(await catalog.RefreshAsync(ct));
    }

    [Fact]
    public async Task WriteRefreshUsesTheConfirmedCommitAndManualRefreshReadsTheBranch()
    {
        using CatalogHandler handler = new(RuntimeTree("saved"));
        using FakeSession session = new(handler);
        MarkazorContentCatalog catalog = new(session, new MarkazorOptions());
        CancellationToken ct = TestContext.Current.CancellationToken;
        catalog.UpsertDocument("drafts/runtime.md", "---\ntitle: Saved title\n---\nArticle", "saved");

        IReadOnlyList<MarkazorContentEntry> written = await catalog.RefreshAtCommitAsync("commit-1", ct);

        Assert.Equal("Saved title", Assert.Single(written).Title);
        Assert.False(catalog.IsBuildIndexFallback);
        Assert.Null(catalog.Warning);
        Assert.Equal(0, handler.BranchReads);
        Assert.Equal(0, handler.BlobCount);

        handler.TreeBody = RuntimeTree("remote");
        Assert.Equal("GitHub remote", Assert.Single(await catalog.RefreshAsync(ct)).Title);
        Assert.Equal(1, handler.BranchReads);
    }

    [Theory]
    [InlineData("other-commit", "tree-1")]
    [InlineData("commit-1", "other-tree")]
    public async Task MismatchedCommitOrTreeCannotUndoAConfirmedWrite(string requestedCommit, string returnedTree)
    {
        using CatalogHandler handler = new($$"""{"sha":"{{returnedTree}}","truncated":false,"tree":[]}""");
        using FakeSession session = new(handler);
        MarkazorContentCatalog catalog = new(session, new MarkazorOptions());
        catalog.UpsertDocument("drafts/runtime.md", "---\ntitle: Saved title\n---\nArticle", "saved");

        IReadOnlyList<MarkazorContentEntry> entries = await catalog.RefreshAtCommitAsync(requestedCommit, TestContext.Current.CancellationToken);

        Assert.Equal("saved", Assert.Single(entries).Sha);
        Assert.Contains("preserved", catalog.Warning, StringComparison.Ordinal);
        Assert.Equal(0, handler.BranchReads);
    }

    [Fact]
    public async Task OlderRefreshCannotOverwriteANewerSaveOrResurrectADeletion()
    {
        using CatalogHandler handler = new(RuntimeTree("old"));
        using FakeSession session = new(handler);
        MarkazorContentCatalog catalog = new(session, new MarkazorOptions());
        CancellationToken ct = TestContext.Current.CancellationToken;
        TaskCompletionSource wait = new(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.BlobDelay = wait.Task;
        Task<IReadOnlyList<MarkazorContentEntry>> first = catalog.RefreshAsync(ct);
        Assert.False(first.IsCompleted);
        catalog.UpsertDocument("drafts/runtime.md", "---\ntitle: Saved\n---\nArticle", "new");
        wait.SetResult();
        Assert.Equal("Saved", Assert.Single(await first.ConfigureAwait(true)).Title);

        TaskCompletionSource next = new(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.BlobDelay = next.Task;
        Task<IReadOnlyList<MarkazorContentEntry>> second = catalog.RefreshAsync(ct);
        Assert.False(second.IsCompleted);
        catalog.Remove("drafts/runtime.md");
        next.SetResult();
        Assert.Empty(await second.ConfigureAwait(true));
    }

    [Fact]
    public async Task NetworkFailurePreservesRecentChangesAndIncompleteMetadataIsRetried()
    {
        using CatalogHandler handler = new(RuntimeTree("old"));
        using FakeSession session = new(handler);
        MarkazorContentCatalog catalog = new(session, new MarkazorOptions());
        CancellationToken ct = TestContext.Current.CancellationToken;
        catalog.UpsertDocument("drafts/runtime.md", "---\ntitle: Saved\n---\nArticle", "new");
        handler.BlobDelay = Task.FromException(new HttpRequestException("Offline"));
        Assert.Equal("Saved", Assert.Single(await catalog.RefreshAsync(ct)).Title);
        Assert.Contains("previous list", catalog.Warning, StringComparison.Ordinal);
        handler.BlobDelay = Task.CompletedTask;
        handler.BlobAvailable = false;
        Assert.Equal("runtime", Assert.Single(await catalog.RefreshAsync(ct)).Title);
        Assert.Contains("filenames", catalog.Warning, StringComparison.Ordinal);
        handler.BlobAvailable = true;
        Assert.Equal("GitHub old", Assert.Single(await catalog.RefreshAsync(ct)).Title);
        Assert.Null(catalog.Warning);
    }

    private static string RuntimeTree(string sha) =>
        $$"""{"sha":"tree-1","truncated":false,"tree":[{"path":"drafts/runtime.md","type":"blob","sha":"{{sha}}"}]}""";

    private static ArticleMeta Article(
        string slug,
        string title,
        string path,
        bool isDraft)
    {
        return new ArticleMeta(
            slug,
            title,
            string.Empty,
            DateTimeOffset.UnixEpoch,
            [],
            null,
            path,
            RoutePath("posts", slug),
            isDraft);
    }

    private static string RoutePath(string routeRoot, string slug)
    {
        return string.Concat(
            Path.AltDirectorySeparatorChar,
            string.Join(Path.AltDirectorySeparatorChar, routeRoot, slug));
    }

    private sealed class FakeSession(CatalogHandler handler) : IMarkazorClientSession, IDisposable
    {
        private readonly HttpClient httpClient = new(handler);
        private readonly MarkazorApiOptions apiOptions = new()
        {
            GitHubApiBaseUri = new Uri("https://github.test/"),
            RepositoryOwner = "owner",
            RepositoryName = "repo",
            DefaultBranch = "main",
        };

        public MarkazorSetupStatus? SetupStatus { get; set; } = new(
            Ready: true,
            MissingSettings: [],
            Site: new MarkazorSitePublicSettings(),
            GitHub: new MarkazorGitHubSettings { ClientId = "client-id" },
            Repository: new MarkazorRepositoryStatus("owner", "repo", "main"),
            Theme: new MarkazorThemeSettings { Name = "default" },
            ExpectedStaticWebAppsBuildSettings: new MarkazorStaticWebAppsBuildSettings(
                "src/App",
                "src/Api",
                "wwwroot"));

        public string? AccessToken => "token";

        public DateTimeOffset? AccessTokenExpiresAtUtc => DateTimeOffset.UtcNow.AddHours(1);

        public bool IsReady => true;

        public bool IsAuthenticated => true;

        public Task<MarkazorSetupStatus?> LoadSetupStatusAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(SetupStatus);
        }

        public Task<MarkazorGitHubAuthorizationResponse> StartGitHubAuthorizationAsync(
            MarkazorGitHubAuthorizationRequest? request = null,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<bool> CompleteGitHubAuthorizationAsync(
            MarkazorGitHubCallbackRequest request,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<bool> RefreshAccessTokenAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(true);
        }

        public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<string?>("token");
        }

        public Task<MarkazorGitHubClientResult<T>> ExecuteGitHubAsync<T>(
            Func<MarkazorGitHubRepositoryClient, string, CancellationToken, Task<MarkazorGitHubClientResult<T>>> operation,
            MarkazorRepositorySettings? repository = null, CancellationToken cancellationToken = default)
        {
            MarkazorGitHubRepositoryClient client = new(
                httpClient,
                apiOptions);

            return operation(client, "token", cancellationToken);
        }

        public void Dispose()
        {
            httpClient.Dispose();
        }
    }

    private sealed class CatalogHandler(string? treeBody = null) : HttpMessageHandler
    {
        public string? TreeBody { get; set; } = treeBody;

        public Task BlobDelay { get; set; } = Task.CompletedTask;

        public int BlobCount { get; private set; }

        public int BranchReads { get; private set; }

        public bool BlobAvailable { get; set; } = true;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (path.Contains("/git/blobs/", StringComparison.Ordinal))
            {
                BlobCount++;
                await BlobDelay.WaitAsync(cancellationToken).ConfigureAwait(false);
                if (!BlobAvailable)
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                string sha = path.Split('/')[^1];
                string markdown = $"---\ntitle: GitHub {sha}\n---\nContent";
                string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(markdown));
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"sha":"{{sha}}","encoding":"base64","content":"{{encoded}}"}""",
                        Encoding.UTF8, "application/json"),
                };
            }

            bool readsBranch = path.Contains("/git/ref/", StringComparison.Ordinal);
            if (readsBranch)
            {
                BranchReads++;
            }

            string body = readsBranch
                ? """{"ref":"refs/heads/main","object":{"sha":"commit-1","type":"commit"}}"""
                : path.Contains("/git/commits/", StringComparison.Ordinal)
                    ? """{"sha":"commit-1","tree":{"sha":"tree-1","type":"tree"}}"""
                : TreeBody ?? """{"sha":"tree-1","truncated":false,"tree":[]}""";

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
        }
    }
}
