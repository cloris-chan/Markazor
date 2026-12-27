using System.Net;
using System.Text;
using Markazor.Core.Auth;
using Markazor.Core.Configuration;
using Markazor.Core.GitHub;
using Markazor.Core.Security;
using Markazor.Core.Setup;
using Markazor.Client;
using Markazor.Content;
using Markazor.Editing;

namespace Markazor.Tests;

public sealed class MarkazorEditorServiceTests
{
    private static MarkazorDraftSelection Selected(string path = "drafts/one.md", string sha = "blob-1") =>
        new(new MarkazorRepositoryStatus("owner", "repo", "main"), path, sha);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicationResolvesNestedBlobVersionsFromTheCreatedTreeBeforeAdvancingTheBranch(bool batch)
    {
        using EditorHandler handler = new();
        EnqueueTree(handler, """
            {"path":"drafts/one.md","type":"blob","sha":"blob-1"},
            {"path":"drafts/two.md","type":"blob","sha":"blob-2"}
            """);
        if (batch)
        {
            handler.Enqueue(HttpStatusCode.OK, Blob("blob-1", "One"));
            handler.Enqueue(HttpStatusCode.OK, Blob("blob-2", "Two"));
        }

        handler.Enqueue(HttpStatusCode.Created, """
            {"sha":"new-tree","tree":[{"path":"posts","type":"tree","sha":"posts-tree"}]}
            """);
        handler.Enqueue(HttpStatusCode.OK, """
            {"sha":"new-tree","tree":[{"path":"posts/one.md","type":"blob","sha":"post-1"},{"path":"posts/two.md","type":"blob","sha":"post-2"}]}
            """);
        handler.Enqueue(HttpStatusCode.Created, """{"sha":"new-commit"}""");
        handler.Enqueue(HttpStatusCode.OK, """{"ref":"refs/heads/main","object":{"sha":"new-commit","type":"commit"}}""");
        using FakeSession session = new(handler);
        MarkazorEditorService editor = new(session, new FakeCatalog(), new TestImages());
        CancellationToken ct = TestContext.Current.CancellationToken;
        if (batch)
        {
            MarkazorBatchPublishResult result = await editor.PublishDraftsAsync([Selected(), Selected("drafts/two.md", "blob-2")], ct);
            Assert.True(result.Succeeded, result.Message);
            Assert.Equal("new-commit", result.CommitSha);
            Assert.Equal(["post-1", "post-2"], result.PublishedDocuments.Select(document => document.Sha));
        }
        else
        {
            MarkazorEditorOperationResult<MarkazorEditorDocument> result = await editor.PublishDraftAsync(
                "drafts/one.md", "One", "blob-1", cancellationToken: ct);
            Assert.True(result.Succeeded, result.Message);
            Assert.Equal("new-commit", result.CommitSha);
            Assert.Equal("post-1", result.Value?.Sha);
        }

        Assert.Single(handler.Requests, request => request.Uri.PathAndQuery.EndsWith("/git/trees/new-tree?recursive=1", StringComparison.Ordinal));
        Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
    }

    [Fact]
    public async Task PublicationDoesNotAdvanceTheBranchIfNewFileVersionsCannotBeVerified()
    {
        using EditorHandler handler = new();
        EnqueueTree(handler, "");
        handler.Enqueue(HttpStatusCode.Created, """{"sha":"new-tree","tree":[]}""");
        handler.Enqueue(HttpStatusCode.OK, """{"sha":"new-tree","tree":[],"truncated":true}""");
        using FakeSession session = new(handler);
        MarkazorEditorService editor = new(session, new FakeCatalog(), new TestImages());

        MarkazorEditorOperationResult<MarkazorEditorDocument> result = await editor.PublishDraftAsync(
            "drafts/one.md", "One", null, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains("versions", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(handler.Requests, request => request.Method == HttpMethod.Patch
            || request.Uri.AbsolutePath.EndsWith("/git/commits", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BatchPublishCreatesOneAtomicCommitForAllDrafts()
    {
        using EditorHandler handler = new();
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"ref":"refs/heads/main","object":{"sha":"commit-1","type":"commit"}}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"sha":"commit-1","tree":{"sha":"tree-1","type":"tree"}}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """
            {
              "sha":"tree-1",
              "truncated":false,
              "tree":[
                {"path":"drafts/one.md","mode":"100644","type":"blob","sha":"blob-1"},
                {"path":"drafts/two.md","mode":"100644","type":"blob","sha":"blob-2"}
              ]
            }
            """);
        handler.Enqueue(HttpStatusCode.OK, Blob("blob-1", "One"));
        handler.Enqueue(HttpStatusCode.OK, Blob("blob-2", "Two"));
        handler.Enqueue(
            HttpStatusCode.Created,
            """
            {
              "sha":"tree-2",
              "truncated":false,
              "tree":[
                {"path":"posts/one.md","mode":"100644","type":"blob","sha":"post-1"},
                {"path":"posts/two.md","mode":"100644","type":"blob","sha":"post-2"}
              ]
            }
            """);
        handler.Enqueue(HttpStatusCode.Created, """{"sha":"commit-2"}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"ref":"refs/heads/main","object":{"sha":"commit-2","type":"commit"}}""");
        using FakeSession session = new(handler);
        FakeCatalog catalog = new();
        MarkazorEditorService editor = new(session, catalog, new TestImages());

        MarkazorBatchPublishResult result = await editor.PublishDraftsAsync(
            [Selected(), Selected("drafts/two.md", "blob-2")],
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("commit-2", result.CommitSha);
        Assert.Equal(2, result.PublishedDocuments.Count);
        Assert.All(result.PublishedDocuments, document =>
            Assert.Contains("draft: false", document.Markdown, StringComparison.Ordinal));
        Assert.Equal(
            ["posts/one.md", "posts/two.md"],
            catalog.Entries.Select(static entry => entry.RelativePath).Order(StringComparer.Ordinal));
        RecordedRequest treeRequest = handler.Requests.Single(request =>
            request.Uri.AbsolutePath.EndsWith("/git/trees", StringComparison.Ordinal)
            && request.Method == HttpMethod.Post);
        Assert.Contains("\"path\":\"posts/one.md\"", treeRequest.Body, StringComparison.Ordinal);
        Assert.Contains("\"path\":\"drafts/one.md\"", treeRequest.Body, StringComparison.Ordinal);
        Assert.Contains("\"path\":\"posts/two.md\"", treeRequest.Body, StringComparison.Ordinal);
        Assert.Contains("\"path\":\"drafts/two.md\"", treeRequest.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BatchPublishRejectsNestedDraftFolder()
    {
        using EditorHandler handler = new();
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"ref":"refs/heads/main","object":{"sha":"commit-1","type":"commit"}}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"sha":"commit-1","tree":{"sha":"tree-1","type":"tree"}}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """
            {
              "sha":"tree-1",
              "truncated":false,
              "tree":[
                {"path":"drafts/archive/idea.md","mode":"100644","type":"blob","sha":"blob-1"}
              ]
            }
            """);
        using FakeSession session = new(handler);
        MarkazorEditorService editor = new(session, new FakeCatalog(), new TestImages());

        MarkazorBatchPublishResult result = await editor.PublishDraftsAsync(
            [Selected("drafts/archive/idea.md")],
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains("Only flat Markdown files under drafts/", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(handler.Requests, request =>
            request.Uri.AbsolutePath.EndsWith("/git/trees", StringComparison.Ordinal)
            && request.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task BatchPublishMovesSingleDraftIntoPosts()
    {
        using EditorHandler handler = new();
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"ref":"refs/heads/main","object":{"sha":"commit-1","type":"commit"}}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"sha":"commit-1","tree":{"sha":"tree-1","type":"tree"}}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """
            {
              "sha":"tree-1",
              "truncated":false,
              "tree":[
                {"path":"drafts/idea.md","mode":"100644","type":"blob","sha":"blob-1"}
              ]
            }
            """);
        handler.Enqueue(HttpStatusCode.OK, Blob("blob-1", "Idea"));
        handler.Enqueue(
            HttpStatusCode.Created,
            """
            {
              "sha":"tree-2",
              "truncated":false,
              "tree":[
                {"path":"posts/idea.md","mode":"100644","type":"blob","sha":"post-1"}
              ]
            }
            """);
        handler.Enqueue(HttpStatusCode.Created, """{"sha":"commit-2"}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"ref":"refs/heads/main","object":{"sha":"commit-2","type":"commit"}}""");
        using FakeSession session = new(handler);
        MarkazorEditorService editor = new(session, new FakeCatalog(), new TestImages());

        MarkazorBatchPublishResult result = await editor.PublishDraftsAsync(
            [Selected("drafts/idea.md")],
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        MarkazorEditorDocument document = Assert.Single(result.PublishedDocuments);
        Assert.Equal("posts/idea.md", document.Path);
    }

    [Fact]
    public async Task BatchPublishRejectsExistingPostDestinationBeforeWriting()
    {
        using EditorHandler handler = new();
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"ref":"refs/heads/main","object":{"sha":"commit-1","type":"commit"}}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"sha":"commit-1","tree":{"sha":"tree-1","type":"tree"}}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """
            {
              "sha":"tree-1",
              "truncated":false,
              "tree":[
                {"path":"drafts/one.md","mode":"100644","type":"blob","sha":"blob-1"},
                {"path":"posts/one.md","mode":"100644","type":"blob","sha":"post-1"}
              ]
            }
            """);
        using FakeSession session = new(handler);
        MarkazorEditorService editor = new(session, new FakeCatalog(), new TestImages());

        MarkazorBatchPublishResult result = await editor.PublishDraftsAsync(
            [Selected()],
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(MarkazorGitHubClientResultKind.Conflict, result.Kind);
        Assert.Contains("already exists", result.Message, StringComparison.Ordinal);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task BatchPublishDoesNotRetryRejectedTreeCreation()
    {
        using EditorHandler handler = new();
        EnqueuePublishAttempt(handler, "1", HttpStatusCode.OK, HttpStatusCode.UnprocessableEntity);
        using FakeSession session = new(handler);
        MarkazorBatchPublishResult result = await new MarkazorEditorService(session, new FakeCatalog(), new TestImages())
            .PublishDraftsAsync([Selected()], TestContext.Current.CancellationToken);
        Assert.False(result.Succeeded);
        Assert.Equal(MarkazorGitHubClientResultKind.Error, result.Kind);
        Assert.Equal(1, result.AttemptCount);
        Assert.Equal(5, handler.Requests.Count);
    }

    [Fact]
    public async Task BatchPublishReportsAllChangedOrMissingDraftsBeforeReadingBlobs()
    {
        using EditorHandler handler = new();
        EnqueuePublishAttempt(handler, "1", HttpStatusCode.OK, draftSha: "changed");
        using FakeSession session = new(handler);
        MarkazorBatchPublishResult result = await new MarkazorEditorService(session, new FakeCatalog(), new TestImages())
            .PublishDraftsAsync([Selected(), Selected("drafts/missing.md", "missing")], TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(MarkazorGitHubClientResultKind.Conflict, result.Kind);
        Assert.Contains("drafts/one.md", result.Message, StringComparison.Ordinal);
        Assert.Contains("drafts/missing.md", result.Message, StringComparison.Ordinal);
        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    [Fact]
    public async Task BatchPublishReportsAllUnverifiedSelectionsBeforeReadingTheBranch()
    {
        using EditorHandler handler = new();
        using FakeSession session = new(handler);
        MarkazorEditorService editor = new(session, new FakeCatalog(), new TestImages());

        MarkazorBatchPublishResult result = await editor.PublishDraftsAsync(
            [Selected(sha: ""), Selected("drafts/another.md") with { Repository = new("owner", "repo", "other") }],
            TestContext.Current.CancellationToken);

        Assert.Equal(MarkazorGitHubClientResultKind.Conflict, result.Kind);
        Assert.Contains("drafts/one.md", result.Message, StringComparison.Ordinal);
        Assert.Contains("drafts/another.md", result.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task BatchPublishStopsIfGitHubReturnsTheWrongDraftBlob()
    {
        using EditorHandler handler = new();
        EnqueueTree(handler, """{"path":"drafts/one.md","type":"blob","sha":"blob-1"}""");
        handler.Enqueue(HttpStatusCode.OK, Blob("wrong-version", "Unseen article"));
        using FakeSession session = new(handler);
        MarkazorEditorService editor = new(session, new FakeCatalog(), new TestImages());

        MarkazorBatchPublishResult result = await editor.PublishDraftsAsync([Selected()], TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains("drafts/one.md", result.Message, StringComparison.Ordinal);
        Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    [Fact]
    public async Task BatchPublishRejectsUnknownVersionOrDifferentTargetWithoutMakingRequests()
    {
        using EditorHandler handler = new();
        using FakeSession session = new(handler);
        MarkazorEditorService editor = new(session, new FakeCatalog(), new TestImages());
        MarkazorDraftSelection other = Selected() with { Repository = new("owner", "repo", "other") };

        foreach (MarkazorDraftSelection draft in new[] { Selected(sha: ""), other })
        {
            MarkazorBatchPublishResult result = await editor.PublishDraftsAsync([draft], TestContext.Current.CancellationToken);
            Assert.Equal(MarkazorGitHubClientResultKind.Conflict, result.Kind);
        }

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task BatchPublishStopsWhenTheSelectedDraftChangesDuringRetry()
    {
        using EditorHandler handler = new();
        EnqueuePublishAttempt(handler, "1", HttpStatusCode.Conflict);
        EnqueuePublishAttempt(handler, "2", HttpStatusCode.OK, draftSha: "unseen");
        using FakeSession session = new(handler);
        MarkazorBatchPublishResult result = await new MarkazorEditorService(session, new FakeCatalog(), new TestImages())
            .PublishDraftsAsync([Selected()], TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(2, result.AttemptCount);
        Assert.False(result.Retryable);
        Assert.Contains("drafts/one.md", result.Message, StringComparison.Ordinal);
        Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
        Assert.DoesNotContain(handler.Requests, request => request.Uri.AbsolutePath.EndsWith("/unseen", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BatchPublishRetriesWholeOperationOnceAfterHeadConflict()
    {
        using EditorHandler handler = new();
        EnqueuePublishAttempt(handler, "1", HttpStatusCode.Conflict);
        EnqueuePublishAttempt(handler, "2", HttpStatusCode.OK);
        using FakeSession session = new(handler);
        MarkazorEditorService editor = new(session, new FakeCatalog(), new TestImages());

        MarkazorBatchPublishResult result = await editor.PublishDraftsAsync(
            [Selected()],
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.AttemptCount);
        Assert.Equal(
            2,
            handler.Requests.Count(request =>
                request.Uri.AbsolutePath.Contains("/git/ref/heads/", StringComparison.Ordinal)));
        Assert.Equal(
            2,
            handler.Requests.Count(request =>
                request.Uri.AbsolutePath.Contains("/git/refs/heads/", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task BatchPublishStopsAfterSecondHeadConflict()
    {
        using EditorHandler handler = new();
        EnqueuePublishAttempt(handler, "1", HttpStatusCode.Conflict);
        EnqueuePublishAttempt(handler, "2", HttpStatusCode.Conflict);
        using FakeSession session = new(handler);
        MarkazorEditorService editor = new(session, new FakeCatalog(), new TestImages());

        MarkazorBatchPublishResult result = await editor.PublishDraftsAsync(
            [Selected()],
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(MarkazorGitHubClientResultKind.Conflict, result.Kind);
        Assert.Equal(2, result.AttemptCount);
    }

    [Fact]
    public async Task SaveConflictReturnsLocalAndRemoteRecoveryData()
    {
        using EditorHandler handler = new();
        EnqueueTree(handler, """{"path":"posts/hello.md","type":"blob","sha":"remote-sha"}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """
            {
              "path":"posts/hello.md",
              "sha":"remote-sha",
              "encoding":"base64",
              "content":"UmVtb3Rl"
            }
            """);
        using FakeSession session = new(handler);
        FakeCatalog catalog = new();
        MarkazorEditorService editor = new(session, catalog, new TestImages());

        MarkazorEditorOperationResult<MarkazorEditorDocument> result = await editor.SaveAsync(
            "posts/hello.md",
            "Local",
            "old-sha",
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(MarkazorGitHubClientResultKind.Conflict, result.Kind);
        Assert.Equal("Local", result.Conflict?.LocalMarkdown);
        Assert.Equal("Remote", result.Conflict?.RemoteMarkdown);
        Assert.Equal("remote-sha", result.Conflict?.RemoteSha);
        Assert.Empty(catalog.Entries);
    }

    [Fact]
    public async Task SuccessfulSaveUpdatesCatalogImmediately()
    {
        using EditorHandler handler = new();
        handler.Enqueue(
            HttpStatusCode.OK,
            """
            {"content":{"path":"drafts/hello.md","sha":"new-sha"},"commit":{"sha":"commit-sha"}}
            """);
        using FakeSession session = new(handler);
        FakeCatalog catalog = new();
        MarkazorEditorService editor = new(session, catalog, new TestImages());
        const string Markdown = """
            ---
            title: Saved title
            draft: true
            ---
            """;

        MarkazorEditorOperationResult<MarkazorEditorDocument> result = await editor.SaveAsync(
            "drafts/hello.md",
            Markdown,
            "old-sha",
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("commit-sha", result.CommitSha);
        MarkazorContentEntry entry = Assert.Single(catalog.Entries);
        Assert.Equal("Saved title", entry.Title);
        Assert.Equal("new-sha", entry.Sha);
    }

    [Fact]
    public async Task SaveWithReferencedAssetCreatesOneAtomicCommit()
    {
        using EditorHandler handler = new();
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"ref":"refs/heads/main","object":{"sha":"commit-1","type":"commit"}}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"sha":"commit-1","tree":{"sha":"tree-1","type":"tree"}}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """
            {
              "sha":"tree-1",
              "truncated":false,
              "tree":[
                {"path":"drafts/hello.md","mode":"100644","type":"blob","sha":"old-sha"}
              ]
            }
            """);
        handler.Enqueue(
            HttpStatusCode.Created,
            """{"sha":"document-blob","encoding":"base64","content":""}""");
        handler.Enqueue(
            HttpStatusCode.Created,
            """{"sha":"asset-blob","encoding":"base64","content":""}""");
        handler.Enqueue(
            HttpStatusCode.Created,
            """
            {
              "sha":"tree-2",
              "truncated":false,
              "tree":[
                {"path":"drafts/hello.md","mode":"100644","type":"blob","sha":"document-blob"},
                {"path":"drafts/assets/hash.png","mode":"100644","type":"blob","sha":"asset-blob"}
              ]
            }
            """);
        handler.Enqueue(HttpStatusCode.Created, """{"sha":"commit-2"}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"ref":"refs/heads/main","object":{"sha":"commit-2","type":"commit"}}""");
        using FakeSession session = new(handler);
        FakeCatalog catalog = new();
        MarkazorEditorService editor = new(session, catalog, new TestImages("../drafts/assets/hash.png"));
        const string Markdown = """
            ---
            title: Saved title
            draft: true
            ---

            ![Image](../drafts/assets/hash.png)
            """;

        MarkazorEditorOperationResult<MarkazorEditorDocument> result = await editor.SaveAsync(
            "drafts/hello.md",
            Markdown,
            "old-sha",
            [new MarkazorEditorAsset("drafts/assets/hash.png", "../drafts/assets/hash.png", "image/png", new byte[] { 1, 2, 3 })],
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("commit-2", result.CommitSha);
        Assert.Equal("document-blob", result.Value?.Sha);
        Assert.Equal("Saved title", Assert.Single(catalog.Entries).Title);
        RecordedRequest[] blobRequests =
        [
            .. handler.Requests.Where(request =>
                request.Uri.AbsolutePath.EndsWith("/git/blobs", StringComparison.Ordinal)),
        ];
        Assert.Equal(2, blobRequests.Length);
        Assert.Contains(blobRequests, request => request.Body.Contains("\"content\":\"AQID\"", StringComparison.Ordinal));
        RecordedRequest treeRequest = handler.Requests.Single(request =>
            request.Uri.AbsolutePath.EndsWith("/git/trees", StringComparison.Ordinal));
        Assert.Contains("\"path\":\"drafts/hello.md\"", treeRequest.Body, StringComparison.Ordinal);
        Assert.Contains("\"sha\":\"document-blob\"", treeRequest.Body, StringComparison.Ordinal);
        Assert.Contains("\"path\":\"drafts/assets/hash.png\"", treeRequest.Body, StringComparison.Ordinal);
        Assert.Contains("\"sha\":\"asset-blob\"", treeRequest.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveWithExistingAssetSkipsBlobUpload()
    {
        using EditorHandler handler = new();
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"ref":"refs/heads/main","object":{"sha":"commit-1","type":"commit"}}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"sha":"commit-1","tree":{"sha":"tree-1","type":"tree"}}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """
            {
              "sha":"tree-1",
              "truncated":false,
              "tree":[
                {"path":"drafts/assets/hash.png","mode":"100644","type":"blob","sha":"asset-blob"}
              ]
            }
            """);
        handler.Enqueue(
            HttpStatusCode.Created,
            """{"sha":"document-blob","encoding":"base64","content":""}""");
        handler.Enqueue(HttpStatusCode.OK, """{"sha":"asset-blob","encoding":"base64","content":"AQID"}""");
        handler.Enqueue(
            HttpStatusCode.Created,
            """
            {
              "sha":"tree-2",
              "truncated":false,
              "tree":[
                {"path":"drafts/hello.md","mode":"100644","type":"blob","sha":"document-blob"}
              ]
            }
            """);
        handler.Enqueue(HttpStatusCode.Created, """{"sha":"commit-2"}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"ref":"refs/heads/main","object":{"sha":"commit-2","type":"commit"}}""");
        using FakeSession session = new(handler);
        MarkazorEditorService editor = new(session, new FakeCatalog(), new TestImages("../drafts/assets/hash.png"));
        const string Markdown = """
            ---
            title: Saved title
            draft: true
            ---

            ![Image](../drafts/assets/hash.png)
            """;

        MarkazorEditorOperationResult<MarkazorEditorDocument> result = await editor.SaveAsync(
            "drafts/hello.md",
            Markdown,
            null,
            [new MarkazorEditorAsset("drafts/assets/hash.png", "../drafts/assets/hash.png", "image/png", new byte[] { 1, 2, 3 })],
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        RecordedRequest blobRequest = Assert.Single(
            handler.Requests,
            request => request.Uri.AbsolutePath.EndsWith("/git/blobs", StringComparison.Ordinal));
        Assert.DoesNotContain("\"content\":\"AQID\"", blobRequest.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PublishUnsavedDraftCreatesPublishedFileWithoutDraftDelete()
    {
        using EditorHandler handler = new();
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"ref":"refs/heads/main","object":{"sha":"commit-1","type":"commit"}}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"sha":"commit-1","tree":{"sha":"tree-1","type":"tree"}}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """
            {
              "sha":"tree-1",
              "truncated":false,
              "tree":[]
            }
            """);
        handler.Enqueue(
            HttpStatusCode.Created,
            """
            {
              "sha":"tree-2",
              "truncated":false,
              "tree":[
                {"path":"posts/new-draft.md","mode":"100644","type":"blob","sha":"post-sha"}
              ]
            }
            """);
        handler.Enqueue(HttpStatusCode.Created, """{"sha":"commit-2"}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"ref":"refs/heads/main","object":{"sha":"commit-2","type":"commit"}}""");
        using FakeSession session = new(handler);
        FakeCatalog catalog = new();
        MarkazorEditorService editor = new(session, catalog, new TestImages());
        const string Markdown = """
            ---
            title: New Draft
            slug: new-draft
            draft: true
            ---

            Body
            """;

        MarkazorEditorOperationResult<MarkazorEditorDocument> result = await editor.PublishDraftAsync(
            "drafts/new-draft.md",
            Markdown,
            draftSha: null,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("commit-2", result.CommitSha);
        Assert.Equal("posts/new-draft.md", result.Value?.Path);
        Assert.Contains("draft: false", result.Value?.Markdown, StringComparison.Ordinal);
        Assert.Equal("posts/new-draft.md", Assert.Single(catalog.Entries).RelativePath);
        RecordedRequest treeRequest = handler.Requests.Single(request =>
            request.Uri.AbsolutePath.EndsWith("/git/trees", StringComparison.Ordinal)
            && request.Method == HttpMethod.Post);
        Assert.Contains("\"path\":\"posts/new-draft.md\"", treeRequest.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"path\":\"drafts/new-draft.md\"", treeRequest.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PublishDirtyDraftWithAssetCreatesOneAtomicCommit()
    {
        using EditorHandler handler = new();
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"ref":"refs/heads/main","object":{"sha":"commit-1","type":"commit"}}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"sha":"commit-1","tree":{"sha":"tree-1","type":"tree"}}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """
            {
              "sha":"tree-1",
              "truncated":false,
              "tree":[
                {"path":"drafts/hello.md","mode":"100644","type":"blob","sha":"draft-sha"}
              ]
            }
            """);
        handler.Enqueue(
            HttpStatusCode.Created,
            """{"sha":"asset-blob","encoding":"base64","content":""}""");
        handler.Enqueue(
            HttpStatusCode.Created,
            """
            {
              "sha":"tree-2",
              "truncated":false,
              "tree":[
                {"path":"posts/hello.md","mode":"100644","type":"blob","sha":"post-sha"},
                {"path":"assets/hash.png","mode":"100644","type":"blob","sha":"asset-blob"}
              ]
            }
            """);
        handler.Enqueue(HttpStatusCode.Created, """{"sha":"commit-2"}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """{"ref":"refs/heads/main","object":{"sha":"commit-2","type":"commit"}}""");
        using FakeSession session = new(handler);
        FakeCatalog catalog = new();
        MarkazorEditorService editor = new(session, catalog, new TestImages("/assets/hash.png"));
        const string Markdown = """
            ---
            title: Hello
            slug: hello
            draft: true
            ---

            Edited body

            ![Image](/assets/hash.png)
            """;

        MarkazorEditorOperationResult<MarkazorEditorDocument> result = await editor.PublishDraftAsync(
            "drafts/hello.md",
            Markdown,
            "draft-sha",
            [new MarkazorEditorAsset("assets/hash.png", "/assets/hash.png", "image/png", new byte[] { 1, 2, 3 })],
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("commit-2", result.CommitSha);
        Assert.Equal("posts/hello.md", result.Value?.Path);
        Assert.Contains("Edited body", result.Value?.Markdown, StringComparison.Ordinal);
        Assert.Contains("draft: false", result.Value?.Markdown, StringComparison.Ordinal);
        Assert.Equal("posts/hello.md", Assert.Single(catalog.Entries).RelativePath);
        Assert.DoesNotContain(handler.Requests, request => request.Uri.AbsolutePath.Contains("/contents/", StringComparison.Ordinal));
        Assert.Single(handler.Requests, request => request.Uri.AbsolutePath.EndsWith("/git/blobs", StringComparison.Ordinal));
        RecordedRequest treeRequest = handler.Requests.Single(request =>
            request.Uri.AbsolutePath.EndsWith("/git/trees", StringComparison.Ordinal)
            && request.Method == HttpMethod.Post);
        Assert.Contains("\"path\":\"posts/hello.md\"", treeRequest.Body, StringComparison.Ordinal);
        Assert.Contains("\"path\":\"drafts/hello.md\"", treeRequest.Body, StringComparison.Ordinal);
        Assert.Contains("\"path\":\"assets/hash.png\"", treeRequest.Body, StringComparison.Ordinal);
        Assert.Contains("\"sha\":\"asset-blob\"", treeRequest.Body, StringComparison.Ordinal);
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PublishingPromotesSharedDraftImagesOnlyOnceWithoutRemovingTheOriginal(bool batch)
    {
        using EditorHandler handler = new();
        EnqueueTree(handler, """
            {"path":"drafts/one.md","type":"blob","sha":"blob-1"},
            {"path":"drafts/two.md","type":"blob","sha":"blob-2"},
            {"path":"drafts/assets/shared.png","type":"blob","sha":"picture"}
            """);
        const string Markdown = """
            ---
            summary: ../drafts/assets/shared.png
            draft: true
            ---
            ![A](../drafts/assets/shared.png)
            ![B](../drafts/assets/shared.png)
            ![Public](../assets/old.png)
            """;
        if (batch)
        {
            handler.Enqueue(HttpStatusCode.OK, MarkdownBlob("blob-1", Markdown));
            handler.Enqueue(HttpStatusCode.OK, MarkdownBlob("blob-2", Markdown));
        }

        EnqueueImageCommit(handler);
        using FakeSession session = new(handler);
        MarkazorEditorService editor = new(session, new FakeCatalog(), new TestImages("../drafts/assets/shared.png", "../assets/old.png"));
        CancellationToken ct = TestContext.Current.CancellationToken;
        IReadOnlyList<MarkazorEditorDocument> documents;
        if (batch)
        {
            MarkazorBatchPublishResult result = await editor.PublishDraftsAsync([Selected(), Selected("drafts/two.md", "blob-2")], ct);
            Assert.True(result.Succeeded, result.Message);
            Assert.Equal(2, result.PublishedDocuments.Count);
            documents = result.PublishedDocuments;
        }
        else
        {
            MarkazorEditorOperationResult<MarkazorEditorDocument> result = await editor.PublishDraftAsync(
                "drafts/one.md", Markdown, "blob-1", cancellationToken: ct);
            Assert.True(result.Succeeded, result.Message);
            documents = [Assert.IsType<MarkazorEditorDocument>(result.Value)];
        }

        Assert.All(documents, document =>
        {
            Assert.Contains("summary: ../drafts/assets/shared.png", document.Markdown, StringComparison.Ordinal);
            Assert.Contains("![A](../assets/shared.png)", document.Markdown, StringComparison.Ordinal);
            Assert.Contains("![B](../assets/shared.png)", document.Markdown, StringComparison.Ordinal);
            Assert.Contains("![Public](../assets/old.png)", document.Markdown, StringComparison.Ordinal);
        });
        RecordedRequest tree = Assert.Single(handler.Requests, request =>
            request.Uri.AbsolutePath.EndsWith("/git/trees", StringComparison.Ordinal));
        Assert.Equal(2, tree.Body.Split("\"path\":\"assets/shared.png\"", StringSplitOptions.None).Length);
        Assert.Contains("\"sha\":\"picture\"", tree.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"path\":\"drafts/assets/", tree.Body, StringComparison.Ordinal);
        Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
    }

    [Theory]
    [InlineData("", "missing")]
    [InlineData("""{"path":"drafts/assets/a.png","type":"blob","sha":"mine"},{"path":"assets/a.png","type":"blob","sha":"other"}""", "already exists")]
    public async Task UnavailableDraftImageStopsPublicationBeforeChanges(string entries, string problem)
    {
        using EditorHandler handler = new();
        EnqueueTree(handler, entries);
        using FakeSession session = new(handler);
        MarkazorEditorOperationResult<MarkazorEditorDocument> result = await new MarkazorEditorService(
            session, new FakeCatalog(), new TestImages("../drafts/assets/a.png"))
            .PublishDraftAsync("drafts/one.md", "![A](../drafts/assets/a.png)", null, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains(problem, result.Message, StringComparison.Ordinal);
        Assert.Contains("a.png", result.Message, StringComparison.Ordinal);
        Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DirectPublicationUploadsOnlyReferencedImagesIntoThePublicFolder(bool referenced)
    {
        using EditorHandler handler = new();
        EnqueueTree(handler, "");
        if (referenced)
        {
            handler.Enqueue(HttpStatusCode.Created, """{"sha":"picture"}""");
        }

        EnqueueImageCommit(handler);
        using FakeSession session = new(handler);
        TestImages images = referenced ? new("../drafts/assets/a.png") : new();
        MarkazorEditorService editor = new(session, new FakeCatalog(), images);
        MarkazorEditorAsset asset = new("drafts/assets/a.png", "../drafts/assets/a.png", "image/png", new byte[] { 1, 2, 3 });
        string markdown = referenced ? "![A](../drafts/assets/a.png)" : "Example: ../drafts/assets/a.png";
        MarkazorEditorOperationResult<MarkazorEditorDocument> result = await editor.PublishDraftAsync(
            "drafts/one.md", markdown, null, [asset], TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Message);
        Assert.Contains(referenced ? "![A](../assets/a.png)" : markdown, result.Value?.Markdown, StringComparison.Ordinal);
        RecordedRequest tree = Assert.Single(handler.Requests, request => request.Uri.AbsolutePath.EndsWith("/git/trees", StringComparison.Ordinal));
        Assert.DoesNotContain("\"path\":\"drafts/", tree.Body, StringComparison.Ordinal);
        Assert.Equal(referenced, tree.Body.Contains("\"path\":\"assets/a.png\"", StringComparison.Ordinal));
        Assert.Equal(referenced, handler.Requests.Exists(request => request.Uri.AbsolutePath.EndsWith("/git/blobs", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task DirectPublicationDoesNotSilentlySubstituteDifferentImageBytes()
    {
        using EditorHandler handler = new();
        EnqueueTree(handler, """{"path":"assets/a.png","type":"blob","sha":"different"}""");
        handler.Enqueue(HttpStatusCode.OK, """{"sha":"different","encoding":"base64","content":"BAUG"}""");
        using FakeSession session = new(handler);
        MarkazorEditorService editor = new(session, new FakeCatalog(), new TestImages("../drafts/assets/a.png"));
        MarkazorEditorAsset asset = new("drafts/assets/a.png", "../drafts/assets/a.png", "image/png", new byte[] { 1, 2, 3 });
        MarkazorEditorOperationResult<MarkazorEditorDocument> result = await editor.PublishDraftAsync(
            "drafts/one.md", "![A](../drafts/assets/a.png)", null, [asset], TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains("already exists", result.Message, StringComparison.Ordinal);
        Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    private static void EnqueueImageCommit(EditorHandler handler)
    {
        handler.Enqueue(HttpStatusCode.Created, """
            {"sha":"new-tree","tree":[{"path":"posts/one.md","type":"blob","sha":"post-1"},{"path":"posts/two.md","type":"blob","sha":"post-2"}]}
            """);
        handler.Enqueue(HttpStatusCode.Created, """{"sha":"new-commit"}""");
        handler.Enqueue(HttpStatusCode.OK, """{"ref":"refs/heads/main","object":{"sha":"new-commit","type":"commit"}}""");
    }


    [Fact]
    public async Task DeletePreservesTheCommitEvenWhenGitHubReturnsNoContent()
    {
        using EditorHandler handler = new();
        handler.Enqueue(HttpStatusCode.OK, """{"content":null,"commit":{"sha":"deleted-in-commit"}}""");
        using FakeSession session = new(handler);

        MarkazorEditorOperationResult result = await new MarkazorEditorService(session, new FakeCatalog(), new TestImages())
            .DeleteAsync("posts/hello.md", "blob-sha", TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("deleted-in-commit", result.CommitSha);
    }

    [Theory]
    [InlineData("""{"path":"posts/other.md","sha":"remote","encoding":"base64","content":"SGVsbG8h"}""")]
    [InlineData("""{"path":"posts/hello.md","sha":"remote","encoding":"base64","content":"!"}""")]
    [InlineData("""{"path":"posts/hello.md","sha":"remote","encoding":"base64"}""")]
    [InlineData("broken JSON")]
    [InlineData(null)]
    public async Task DeleteConflictNeverOffersAnUnverifiedFileForComparison(string? remote)
    {
        using EditorHandler handler = new();
        handler.Enqueue(HttpStatusCode.Conflict, """{"message":"sha mismatch"}""");
        if (remote is null)
        {
            handler.FailContentRead = true;
        }
        else
        {
            handler.Enqueue(HttpStatusCode.OK, remote);
        }
        using FakeSession session = new(handler);
        MarkazorEditorService editor = new(session, new FakeCatalog(), new TestImages());

        MarkazorEditorOperationResult result = await editor.DeleteAsync(
            "posts/hello.md", "old", TestContext.Current.CancellationToken);

        Assert.Equal(MarkazorGitHubClientResultKind.Conflict, result.Kind);
        Assert.Null(result.Conflict);
        Assert.Equal([HttpMethod.Delete, HttpMethod.Get], handler.Methods);
    }

    [Fact]
    public async Task DeleteConflictReturnsLatestShaForExplicitSecondDelete()
    {
        using EditorHandler handler = new();
        handler.Enqueue(HttpStatusCode.Conflict, """{"message":"sha mismatch"}""");
        handler.Enqueue(
            HttpStatusCode.OK,
            """
            {
              "path":"posts/hello.md",
              "sha":"latest-sha",
              "encoding":"base64",
              "content":"UmVtb3Rl"
            }
            """);
        using FakeSession session = new(handler);
        FakeCatalog catalog = new();
        MarkazorEditorService editor = new(session, catalog, new TestImages());

        MarkazorEditorOperationResult result = await editor.DeleteAsync(
            "posts/hello.md",
            "old-sha",
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal("latest-sha", result.Conflict?.RemoteSha);
        Assert.Equal(HttpMethod.Delete, handler.Methods[0]);
        Assert.Equal(HttpMethod.Get, handler.Methods[1]);
    }

    [Theory]
    [InlineData("draft: true", "draft")]
    [InlineData("tags: [CI/CD]", "tag")]
    [InlineData("category: CON", "category")]
    [InlineData("slug: ../oops", "slug")]
    public async Task UpdatingAPostRejectsBuildErrorsBeforeWriting(string field, string diagnostic)
    {
        using EditorHandler handler = new();
        EnqueueTree(handler, """{"path":"posts/current.md","type":"blob","sha":"old"}""");
        using FakeSession session = new(handler);
        MarkazorEditorOperationResult<MarkazorEditorDocument> result = await new MarkazorEditorService(session, new FakeCatalog(), new TestImages())
            .SaveAsync("posts/current.md", $"---\n{field}\n---\nBody", "old", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains("posts/current.md", result.Message, StringComparison.Ordinal);
        Assert.Contains(diagnostic, result.Message, StringComparison.Ordinal);
        Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    [Fact]
    public async Task SaveDoesNotCreatePublicContentOrChangeTheStateOfADraft()
    {
        using EditorHandler handler = new();
        using FakeSession session = new(handler);
        MarkazorEditorService editor = new(session, new FakeCatalog(), new TestImages());
        CancellationToken ct = TestContext.Current.CancellationToken;
        Assert.False((await editor.SaveAsync("posts/one.md", "New", null, cancellationToken: ct)).Succeeded);
        Assert.False((await editor.SaveAsync("drafts/one.md", "---\ndraft: false\n---\nBody", "old", cancellationToken: ct)).Succeeded);
        Assert.False((await editor.SaveAsync("public/site.md", "New", null, cancellationToken: ct)).Succeeded);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SaveAndPublishCheckTheLatestPostBlobsForRouteCollisions(bool save)
    {
        using EditorHandler handler = new();
        EnqueueTree(handler, """
            {"path":"posts/subdir/other.md","type":"blob","sha":"changed"},
            {"path":"posts/current.md","type":"blob","sha":"old"}
            """);
        handler.Enqueue(HttpStatusCode.OK, MarkdownBlob("changed", "---\nslug: INTRO\n---\nUpdated by another author"));
        using FakeSession session = new(handler);
        FakeCatalog catalog = new();
        catalog.UpsertDocument("posts/subdir/other.md", "---\nslug: different\n---\nOld", "previous");
        MarkazorEditorService editor = new(session, catalog, new TestImages());
        const string Markdown = "---\nslug: intro\n---\nText";
        CancellationToken ct = TestContext.Current.CancellationToken;
        MarkazorEditorOperationResult<MarkazorEditorDocument> result = save
            ? await editor.SaveAsync("posts/current.md", Markdown, "old", cancellationToken: ct)
            : await editor.PublishDraftAsync("drafts/new.md", Markdown, null, cancellationToken: ct);

        Assert.False(result.Succeeded);
        Assert.Contains("Duplicate published route", result.Message, StringComparison.Ordinal);
        Assert.Contains("posts/subdir/other.md", result.Message, StringComparison.Ordinal);
        Assert.Contains(save ? "posts/current.md" : "posts/new.md", result.Message, StringComparison.Ordinal);
        Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    [Fact]
    public async Task BatchPublishRejectsRoutesDuplicatedWithinTheBatch()
    {
        using EditorHandler handler = new();
        EnqueueTree(handler, """
            {"path":"drafts/one.md","type":"blob","sha":"blob-1"},
            {"path":"drafts/two.md","type":"blob","sha":"blob-2"}
            """);
        handler.Enqueue(HttpStatusCode.OK, MarkdownBlob("blob-1", "---\nslug: hello\n---\nOne"));
        handler.Enqueue(HttpStatusCode.OK, MarkdownBlob("blob-2", "---\nslug: Hello\n---\nTwo"));
        using FakeSession session = new(handler);
        MarkazorBatchPublishResult result = await new MarkazorEditorService(session, new FakeCatalog(), new TestImages())
            .PublishDraftsAsync([Selected(), Selected("drafts/two.md", "blob-2")], TestContext.Current.CancellationToken);
        Assert.False(result.Succeeded);
        Assert.Contains("posts/one.md", result.Message, StringComparison.Ordinal);
        Assert.Contains("posts/two.md", result.Message, StringComparison.Ordinal);
        Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    [Fact]
    public async Task PublishStopsWhenAnExistingPostCannotBeVerified()
    {
        using EditorHandler handler = new();
        EnqueueTree(handler, """{"path":"posts/other.md","type":"blob","sha":"other"}""");
        handler.Enqueue(HttpStatusCode.Forbidden, """{"message":"forbidden"}""");
        using FakeSession session = new(handler);
        MarkazorEditorOperationResult<MarkazorEditorDocument> result = await new MarkazorEditorService(session, new FakeCatalog(), new TestImages())
            .PublishDraftAsync("drafts/one.md", "One", null, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains("posts/other.md", result.Message, StringComparison.Ordinal);
        Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    [Fact]
    public async Task UpdatingTheSamePostUsesTheValidatedCommitAsParent()
    {
        using EditorHandler handler = new();
        EnqueueTree(handler, """{"path":"posts/current.md","type":"blob","sha":"old"}""");
        handler.Enqueue(HttpStatusCode.Created, """{"sha":"new-blob"}""");
        handler.Enqueue(HttpStatusCode.Created, """{"sha":"new-tree","tree":[]}""");
        handler.Enqueue(HttpStatusCode.Created, """{"sha":"new-commit"}""");
        handler.Enqueue(HttpStatusCode.OK, """{"ref":"refs/heads/main","object":{"sha":"new-commit","type":"commit"}}""");
        using FakeSession session = new(handler);
        MarkazorEditorOperationResult<MarkazorEditorDocument> result = await new MarkazorEditorService(session, new FakeCatalog(), new TestImages())
            .SaveAsync("posts/current.md", "Changed", "old", cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("new-commit", result.CommitSha);
        Assert.Equal("new-blob", result.Value?.Sha);
        Assert.Contains("\"parents\":[\"commit-1\"]", handler.Requests[^2].Body, StringComparison.Ordinal);
        Assert.Equal(HttpMethod.Patch, handler.Requests[^1].Method);
        Assert.DoesNotContain("\"force\":true", handler.Requests[^1].Body, StringComparison.Ordinal);
    }

    private static void EnqueueTree(EditorHandler handler, string entries)
    {
        handler.Enqueue(HttpStatusCode.OK, """{"ref":"refs/heads/main","object":{"sha":"commit-1","type":"commit"}}""");
        handler.Enqueue(HttpStatusCode.OK, """{"sha":"commit-1","tree":{"sha":"tree-1","type":"tree"}}""");
        handler.Enqueue(HttpStatusCode.OK, $$"""{"sha":"tree-1","truncated":false,"tree":[{{entries}}]}""");
    }

    private sealed class TestImages(params string[] urls) : IMarkazorMarkdownImages
    {
        public ValueTask<string[]> GetUrlsAsync(string body, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(urls);

        public ValueTask<string> RewriteAsync(string body, IReadOnlyDictionary<string, string> replacements,
            CancellationToken cancellationToken = default)
        {
            foreach ((string url, string replacement) in replacements)
            {
                body = body.Replace("](" + url + ")", "](" + replacement + ")", StringComparison.Ordinal);
            }

            return ValueTask.FromResult(body);
        }
    }

    private sealed class FakeCatalog : IMarkazorContentCatalog
    {
        private readonly List<MarkazorContentEntry> entries = [];

        public IReadOnlyList<MarkazorContentEntry> Entries => entries;

        public bool IsBuildIndexFallback => false;

        public string? Warning => null;

        public Task<IReadOnlyList<MarkazorContentEntry>> RefreshAsync(
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Entries);
        }

        public void UpsertDocument(string path, string markdown, string? sha)
        {
            entries.RemoveAll(entry => string.Equals(entry.RelativePath, path, StringComparison.Ordinal));
            entries.Add(new MarkazorContentEntry(
                MarkdownContent.ParseArticleMeta(path, markdown),
                sha,
                ExistsOnGitHub: true));
        }

        public void Remove(string path)
        {
            entries.RemoveAll(entry => string.Equals(entry.RelativePath, path, StringComparison.Ordinal));
        }
    }

    private static void EnqueuePublishAttempt(
        EditorHandler handler,
        string suffix,
        HttpStatusCode updateRefStatus,
        HttpStatusCode treeStatus = HttpStatusCode.Created,
        string draftSha = "blob-1")
    {
        handler.Enqueue(
            HttpStatusCode.OK,
            $"{{\"ref\":\"refs/heads/main\",\"object\":{{\"sha\":\"commit-{suffix}\",\"type\":\"commit\"}}}}");
        handler.Enqueue(
            HttpStatusCode.OK,
            $"{{\"sha\":\"commit-{suffix}\",\"tree\":{{\"sha\":\"tree-{suffix}\",\"type\":\"tree\"}}}}");
        handler.Enqueue(
            HttpStatusCode.OK,
            $$"""
            {
              "sha":"tree-{{suffix}}",
              "truncated":false,
              "tree":[
                {"path":"drafts/one.md","mode":"100644","type":"blob","sha":"{{draftSha}}"}
              ]
            }
            """);
        handler.Enqueue(HttpStatusCode.OK, Blob(draftSha, "One"));
        handler.Enqueue(
            treeStatus,
            $$"""
            {
              "sha":"new-tree-{{suffix}}",
              "truncated":false,
              "tree":[
                {"path":"posts/one.md","mode":"100644","type":"blob","sha":"post-{{suffix}}"}
              ]
            }
            """);
        handler.Enqueue(HttpStatusCode.Created, $"{{\"sha\":\"new-commit-{suffix}\"}}");
        handler.Enqueue(
            updateRefStatus,
            updateRefStatus == HttpStatusCode.OK
                ? $"{{\"ref\":\"refs/heads/main\",\"object\":{{\"sha\":\"new-commit-{suffix}\",\"type\":\"commit\"}}}}"
                : """{"message":"Reference update failed"}""");
    }

    private static string Blob(string sha, string title)
    {
        string markdown = $$"""
            ---
            title: {{title}}
            draft: true
            ---

            Body
            """;

        return MarkdownBlob(sha, markdown);
    }

    private static string MarkdownBlob(string sha, string markdown)
    {
        return $$"""
            {
              "sha":"{{sha}}",
              "encoding":"base64",
              "content":"{{Convert.ToBase64String(Encoding.UTF8.GetBytes(markdown))}}"
            }
            """;
    }

    private sealed class FakeSession(EditorHandler handler) : IMarkazorClientSession, IDisposable
    {
        private readonly HttpClient httpClient = new(handler);
        private readonly MarkazorApiOptions apiOptions = new()
        {
            GitHubApiBaseUri = new Uri("https://github.test/"),
            RepositoryOwner = "owner",
            RepositoryName = "repo",
            DefaultBranch = "main",
        };

        public MarkazorSetupStatus? SetupStatus { get; } = new(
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

    private sealed class EditorHandler : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode StatusCode, string Body)> responses = [];

        public List<HttpMethod> Methods { get; } = [];

        public List<RecordedRequest> Requests { get; } = [];

        public bool FailContentRead { get; set; }

        public void Enqueue(HttpStatusCode statusCode, string body)
        {
            responses.Enqueue((statusCode, body));
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Methods.Add(request.Method);
            string requestBody = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri ?? new Uri("about:blank"),
                requestBody));
            if (FailContentRead && request.Method == HttpMethod.Get)
            {
                throw new HttpRequestException("offline");
            }

            (HttpStatusCode statusCode, string responseBody) = responses.Dequeue();

            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed record RecordedRequest(HttpMethod Method, Uri Uri, string Body);
}
