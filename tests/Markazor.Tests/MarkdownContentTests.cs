using Markazor.Content;

namespace Markazor.Tests;

public sealed class MarkdownContentTests
{
    [Fact]
    public void StripFrontMatterReturnsBodyOnly()
    {
        const string Markdown = """
            ---
            title: Hello
            ---

            # Hello
            """;

        string body = MarkdownContent.StripFrontMatter(Markdown);

        Assert.Equal("# Hello", body);
    }

    [Theory]
    [InlineData("")]
    [InlineData("---\ntitle: Example\n---\n\n")]
    public void RemovingFrontMatterPreservesMarkdownIndentationAndLineEndings(string prefix)
    {
        const string Body = "    Console.WriteLine(\"中文😀\");\r\n\r\n";
        Assert.Equal(Body, MarkdownContent.StripFrontMatter(prefix + Body));
    }

    [Theory]
    [InlineData("draft: true")]
    [InlineData("draft: true\ndraft: true")]
    public void MarkAsPublishedReplacesDraftFlag(string flags)
    {
        const string Markdown = """
            ---
            title: Draft
            draft: true
            ---

            Body
            """;

        string published = MarkdownContent.MarkAsPublished(Markdown.Replace("draft: true", flags, StringComparison.Ordinal));

        Assert.Contains("draft: false", published, StringComparison.Ordinal);
        Assert.DoesNotContain("draft: true", published, StringComparison.Ordinal);
    }

    [Fact]
    public void MarkAsPublishedAddsDraftFlagWhenFrontMatterExists()
    {
        const string Markdown = """
            ---
            title: Draft
            ---

            Body
            """;

        string published = MarkdownContent.MarkAsPublished(Markdown);

        Assert.Contains("draft: false", published, StringComparison.Ordinal);
    }

    [Fact]
    public void SplitDocumentReturnsTypedMetadataAndBodyOnly()
    {
        const string Markdown = """
            ---
            slug: hello-article
            title: "Hello Article"
            summary: "Short summary"
            publishedAt: 2026-06-06T12:30:00Z
            draft: true
            tags: [dotnet, "blazor"]
            category: "Ideas"
            custom: keep
            ---

            # Body
            """;

        MarkdownDocument document = MarkdownContent.SplitDocument(
            ContentPath("drafts", "hello-article.md"),
            Markdown);

        Assert.Equal("# Body", document.Body);
        Assert.Equal("hello-article", document.Metadata.Slug);
        Assert.Equal("Hello Article", document.Metadata.Title);
        Assert.Equal("Short summary", document.Metadata.Summary);
        Assert.True(document.Metadata.IsDraft);
        Assert.Equal(["dotnet", "blazor"], document.Metadata.Tags);
        Assert.Equal("Ideas", document.Metadata.Category);
        Assert.Equal(["custom: keep"], document.Metadata.AdditionalFrontMatterLines);
    }

    [Fact]
    public void ComposeDocumentWritesFrontMatterAndPreservesUnknownLines()
    {
        MarkdownDocumentMetadata metadata = new(
            "hello",
            "Hello \"World\"",
            @"Summary in C:\docs\",
            new DateTimeOffset(2026, 6, 6, 12, 30, 0, TimeSpan.Zero),
            IsDraft: true,
            ["dotnet", "blazor", "reader, writer", "don't", "quoted \"tag\""],
            "Ideas",
            ["custom: keep"]);

        string markdown = MarkdownContent.ComposeDocument(metadata, "# Body");

        Assert.Contains("slug: hello", markdown, StringComparison.Ordinal);
        Assert.Contains("title: \"Hello \\\"World\\\"\"", markdown, StringComparison.Ordinal);
        Assert.Contains("publishedAt: 2026-06-06T12:30:00Z", markdown, StringComparison.Ordinal);
        Assert.Contains("draft: true", markdown, StringComparison.Ordinal);
        Assert.Contains("category: \"Ideas\"", markdown, StringComparison.Ordinal);
        Assert.Contains("custom: keep", markdown, StringComparison.Ordinal);
        Assert.EndsWith("# Body", markdown, StringComparison.Ordinal);
        MarkdownDocument document = MarkdownContent.SplitDocument("drafts/hello.md", markdown);
        Assert.Equal(metadata.Title, document.Metadata.Title);
        Assert.Equal(metadata.Summary, document.Metadata.Summary);
        Assert.Equal(metadata.Tags, document.Metadata.Tags);
        Assert.Equal(metadata.AdditionalFrontMatterLines, document.Metadata.AdditionalFrontMatterLines);
    }

    [Fact]
    public void ParseArticleMetaUsesFrontMatterAndPathDefaults()
    {
        const string Markdown = """
            ---
            title: "Runtime title"
            summary: Updated
            publishedAt: 2026-06-05
            draft: true
            tags: [one, two]
            ---

            Body
            """;

        ArticleMeta article = MarkdownContent.ParseArticleMeta(
            "drafts/runtime.md",
            Markdown);

        Assert.Equal("runtime", article.Slug);
        Assert.Equal("Runtime title", article.Title);
        Assert.Equal(["one", "two"], article.Tags);
        Assert.True(article.IsDraft);
        Assert.Equal(RoutePath("posts", "runtime"), article.Route);
    }

    [Fact]
    public void ParseArticleMetaEscapesReservedCharactersInContentPath()
    {
        ArticleMeta article = MarkdownContent.ParseArticleMeta(
            ContentPath("posts", "C# writing%.md"),
            "# Reserved filename");

        Assert.Equal("/_markazor/content/posts/C%23%20writing%25.md.json", article.ContentPath);
    }

    [Fact]
    public void TryCreatePublishedPathFromDraftMapsFlatFilesToPosts()
    {
        bool mapped = MarkdownContent.TryCreatePublishedPathFromDraft(
            ContentPath("drafts", "idea.md"),
            ContentPath("drafts"),
            ContentPath("posts"),
            out string? publishedPath);

        Assert.True(mapped);
        Assert.Equal(ContentPath("posts", "idea.md"), publishedPath);
    }

    [Fact]
    public void TryCreatePublishedPathFromDraftRejectsNestedDraftFolders()
    {
        bool mapped = MarkdownContent.TryCreatePublishedPathFromDraft(
            ContentPath("drafts", "archive", "idea.md"),
            ContentPath("drafts"),
            ContentPath("posts"),
            out string? publishedPath);

        Assert.False(mapped);
        Assert.Null(publishedPath);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("a/b")]
    [InlineData("CON.txt")]
    [InlineData("lPt9")]
    [InlineData("index.HTML")]
    [InlineData("trailing.")]
    [InlineData("end ")]
    [InlineData("..")]
    public void PublishedPathRulesAreSharedBySlugsCategoriesAndTags(string invalid)
    {
        const string Path = "posts/hello.md";
        Assert.Contains("slug", PublishedArticleValidator.ValidateFields(Path, invalid, null, []), StringComparison.Ordinal);
        Assert.Contains("category", PublishedArticleValidator.ValidateFields(Path, "ok", invalid, []), StringComparison.Ordinal);
        Assert.Contains("tag", PublishedArticleValidator.ValidateFields(Path, "ok", null, [invalid]), StringComparison.Ordinal);
    }

    [Fact]
    public void PublishedPathsAcceptChineseAndEnforceTheSegmentLengthLimit()
    {
        const string Path = "posts/hello.md";
        Assert.Null(PublishedArticleValidator.ValidateFields(Path, "臺灣旅行", "攝影", ["街景", new string('a', 120)]));
        Assert.Contains("tag", PublishedArticleValidator.ValidateFields(Path, "ok", null, [new string('a', 121)]), StringComparison.Ordinal);
    }

    private static string ContentPath(params string[] segments)
    {
        return string.Join(Path.AltDirectorySeparatorChar, segments);
    }

    private static string RoutePath(string routeRoot, string slug)
    {
        return string.Concat(
            Path.AltDirectorySeparatorChar,
            string.Join(Path.AltDirectorySeparatorChar, routeRoot, slug));
    }
}
