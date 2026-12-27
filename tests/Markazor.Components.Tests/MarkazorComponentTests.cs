using System.Text.Json;
using Bunit;
using Markazor.Client;
using Markazor.Content;
using Markazor.Core.Auth;
using Markazor.Core.GitHub;
using Markazor.Core.Setup;
using Markazor.Editing;
using Markazor.Pwa;
using Markazor.Reading;
using Microsoft.Extensions.DependencyInjection;

namespace Markazor.Components.Tests;

public sealed class MarkazorComponentTests
{
    [Theory]
    [InlineData("/", "Markazor Site.")]
    [InlineData("/page/2", "Markazor Site.")]
    [InlineData("/posts", "Posts")]
    [InlineData("/posts/page/2", "Posts")]
    [InlineData("/posts/missing", "Article not found")]
    [InlineData("/categories", "Categories")]
    [InlineData("/categories/Reading", "Reading")]
    [InlineData("/categories/Reading/page/2", "Reading")]
    [InlineData("/tags", "Tags")]
    [InlineData("/tags/C%23", "#C#")]
    [InlineData("/tags/C%23/page/2", "#C#")]
    [InlineData("/archive", "Archive")]
    [InlineData("/not-found", "Page not found")]
    [InlineData("/missing", "Page not found")]
    public void BuiltInApplicationRoutesUseTheReaderLayout(string route, string heading)
    {
        using BunitContext context = new();
        using HttpClient httpClient = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<IMarkazorReaderService>(new MarkazorReaderService(httpClient, new Markazor.Configuration.MarkazorOptions()));
        context.Services.AddSingleton<IMarkazorPwaUpdateService>(new FakePwaUpdateService());
        context.Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().NavigateTo(route);

        IRenderedComponent<MarkazorApp> component = context.Render<MarkazorApp>();

        Assert.Equal(heading, component.Find(".site-shell main h1").TextContent);
        Assert.Single(component.FindAll(".site-shell"));
    }

    [Fact]
    public void ArticleListShowsAnAccessibleEmptyState()
    {
        using BunitContext context = new();
        IRenderedComponent<ArticleList> component = context.Render<ArticleList>(parameters => parameters
            .Add(static item => item.Page, new MarkazorArticlePage([], 1, 10, 0, 1))
            .Add(static item => item.EmptyMessage, "No articles have been published."));

        Assert.Contains("No articles have been published.", component.Find("[role='status']").TextContent, StringComparison.Ordinal);
        Assert.Empty(component.FindAll(".markazor-reader-card"));
        Assert.Empty(component.FindAll(".markazor-pagination"));
    }

    [Fact]
    public void ArticleListContinuesNumberingAcrossPages()
    {
        using BunitContext context = new();
        IRenderedComponent<ArticleList> component = context.Render<ArticleList>(parameters => parameters
            .Add(static item => item.Page, new MarkazorArticlePage([ReaderArticle("second", "Second", null, [])], 2, 1, 2, 2))
            .Add(static item => item.PageLinkFactory, static number => MarkazorReaderRoutes.Page("/posts", number)));

        Assert.Equal("02", component.Find(".markazor-reader-entry-number").TextContent);
        Assert.Equal("true", component.Find(".markazor-reader-entry-number").GetAttribute("aria-hidden"));
        Assert.Equal("/posts", component.Find(".markazor-pagination a[rel='prev']").GetAttribute("href"));
        Assert.Empty(component.FindAll(".markazor-pagination a[rel='next']"));
    }

    [Fact]
    public void ReaderHomeUsesConfiguredIdentityAndPublishedContent()
    {
        using BunitContext context = new();
        using HttpClient httpClient = new();
        Markazor.Configuration.MarkazorOptions options = new()
        {
            Articles =
            [
                ReaderArticle("first", "First post", null, []),
                ReaderArticle("second", "Second post", null, []),
                ReaderArticle("third", "Third post", null, []),
                ReaderArticle("private", "Private draft", null, []) with { IsDraft = true },
            ],
        };
        options.Site.Name = "A personal journal";
        options.Site.Description = "Writing from my own corner.";
        options.Site.PageSize = 1;
        context.Services.AddSingleton<IMarkazorReaderService>(new MarkazorReaderService(httpClient, options));

        IRenderedComponent<ReaderHome> component = context.Render<ReaderHome>(parameters => parameters.Add(static item => item.Page, 2));

        Assert.Contains(options.Site.Name, component.Find("h1").TextContent, StringComparison.Ordinal);
        Assert.Equal(options.Site.Description, component.Find(".reader-intro-description").TextContent);
        Assert.Equal("03", component.Find(".reader-colophon-index a[href='/posts'] small").TextContent);
        Assert.Equal("00", component.Find(".reader-colophon-index a[href='/categories'] small").TextContent);
        Assert.Equal("00", component.Find(".reader-colophon-index a[href='/tags'] small").TextContent);
        Assert.Equal("01", component.Find(".reader-colophon-index a[href='/archive'] small").TextContent);
        Assert.Single(component.FindAll(".markazor-reader-card"));
        Assert.Equal("/posts/second", component.Find(".markazor-reader-card h2 a").GetAttribute("href"));
        Assert.DoesNotContain("Private draft", component.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void ReaderMenuSupportsEscapeAndClosesAfterNavigation()
    {
        using BunitContext context = new();
        using HttpClient httpClient = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<IMarkazorReaderService>(new MarkazorReaderService(httpClient, new Markazor.Configuration.MarkazorOptions()));
        context.Services.AddSingleton<IMarkazorPwaUpdateService>(new FakePwaUpdateService());
        context.Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().NavigateTo("/posts");

        IRenderedComponent<ReaderShell> component = context.Render<ReaderShell>(parameters => parameters.AddChildContent("<h1>Posts</h1>"));

        Assert.Equal("page", component.Find("#reader-navigation a[href='/posts']").GetAttribute("aria-current"));
        Assert.Equal("false", component.Find(".site-menu-toggle").GetAttribute("aria-expanded"));
        component.Find(".site-menu-toggle").Click();
        Assert.Equal("true", component.Find(".site-menu-toggle").GetAttribute("aria-expanded"));
        component.Find(".site-header").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        Assert.Equal("false", component.Find(".site-menu-toggle").GetAttribute("aria-expanded"));
        component.Find(".site-menu-toggle").Click();
        component.Find("#reader-navigation a[href='/tags']").Click();
        Assert.Equal("false", component.Find(".site-menu-toggle").GetAttribute("aria-expanded"));
        Assert.Equal("#main-content", component.Find(".markazor-skip-link").GetAttribute("href"));
        Assert.NotNull(component.Find("main#main-content"));
    }

    [Fact]
    public void StudioPageFollowsLocationChangesBetweenSections()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<IMarkazorClientSession>(new FakeSession());
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: true, canPush: true)));
        context.Services.AddSingleton<IMarkazorSettingsSyncService>(new FakeSettingsSyncService());
        context.Services.AddSingleton<IMarkazorContentCatalog>(new FakeCatalog());
        context.Services.AddSingleton<IMarkazorMarkdownImages, MarkazorMarkdownImages>();
        context.Services.AddSingleton<IMarkazorEditorService>(new FakeEditor());
        context.Services.AddSingleton<IMarkazorPwaUpdateService>(new FakePwaUpdateService());
        Microsoft.AspNetCore.Components.NavigationManager navigation =
            context.Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();
        navigation.NavigateTo("/studio/settings");

        IRenderedComponent<MarkazorApp> component = context.Render<MarkazorApp>();

        component.WaitForAssertion(() =>
        {
            Assert.Equal("Settings", component.Find("h1").TextContent);
            Assert.Equal("page", component.Find("a[href='/studio/settings']").GetAttribute("aria-current"));
            Assert.Null(component.Find("a[href='/studio/setup']").GetAttribute("aria-current"));
        });

        navigation.NavigateTo("/studio/write");

        component.WaitForAssertion(() =>
        {
            Assert.Equal("Write", component.Find("h1").TextContent);
            Assert.Equal("page", component.Find("a[href='/studio/write']").GetAttribute("aria-current"));
            Assert.Null(component.Find("a[href='/studio/settings']").GetAttribute("aria-current"));
        });

        navigation.NavigateTo("/studio/settings");

        component.WaitForAssertion(() =>
        {
            Assert.Equal("Settings", component.Find("h1").TextContent);
            Assert.Equal("page", component.Find("a[href='/studio/settings']").GetAttribute("aria-current"));
            Assert.Null(component.Find("a[href='/studio/write']").GetAttribute("aria-current"));
        });
    }

    [Fact]
    public void ArticleListRendersMetadataTaxonomyAndPagination()
    {
        using BunitContext context = new();
        MarkazorArticlePage page = new(
            [ReaderArticle("hello", "Hello", "General", ["intro"])],
            PageNumber: 2,
            PageSize: 1,
            TotalItems: 3,
            TotalPages: 3);

        IRenderedComponent<ArticleList> component = context.Render<ArticleList>(parameters => parameters
            .Add(static item => item.Page, page)
            .Add(static item => item.PageLinkFactory, static number => MarkazorReaderRoutes.Page("/", number)));

        Assert.Contains("href=\"/posts/hello\"", component.Markup, StringComparison.Ordinal);
        Assert.Contains("href=\"/categories/general\"", component.Markup, StringComparison.Ordinal);
        Assert.Contains("href=\"/tags/intro\"", component.Markup, StringComparison.Ordinal);
        Assert.Contains("rel=\"prev\" href=\"/\"", component.Markup, StringComparison.Ordinal);
        Assert.Contains("rel=\"next\" href=\"/page/3\"", component.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void ArticleViewRendersSafeHtmlAndAdjacentNavigation()
    {
        using BunitContext context = new();
        ArticleMeta article = ReaderArticle("current", "Current", "General", ["dotnet"]);
        MarkazorArticleNavigation navigation = new(
            ReaderArticle("older", "Older", null, []),
            ReaderArticle("newer", "Newer", null, []));

        IRenderedComponent<ArticleView> component = context.Render<ArticleView>(parameters => parameters
            .Add(static item => item.Article, article)
            .Add(static item => item.Content, new MarkdownRenderResult("<h2>Rendered body</h2>", []))
            .Add(static item => item.Navigation, navigation));

        Assert.Contains("<h2>Rendered body</h2>", component.Markup, StringComparison.Ordinal);
        Assert.Contains("class=\"markazor-article-navigation-previous\" rel=\"prev\" href=\"/posts/older\"", component.Markup, StringComparison.Ordinal);
        Assert.Contains("class=\"markazor-article-navigation-next\" rel=\"next\" href=\"/posts/newer\"", component.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void ArticleViewMarksNextNavigationWhenPreviousArticleIsMissing()
    {
        using BunitContext context = new();
        ArticleMeta article = ReaderArticle("current", "Current", "General", ["dotnet"]);
        MarkazorArticleNavigation navigation = new(null, ReaderArticle("newer", "Newer", null, []));

        IRenderedComponent<ArticleView> component = context.Render<ArticleView>(parameters => parameters
            .Add(static item => item.Article, article)
            .Add(static item => item.Content, new MarkdownRenderResult("<p>Rendered body</p>", []))
            .Add(static item => item.Navigation, navigation));

        Assert.DoesNotContain("markazor-article-navigation-previous", component.Markup, StringComparison.Ordinal);
        Assert.Contains("class=\"markazor-article-navigation-next\" rel=\"next\" href=\"/posts/newer\"", component.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void PwaPromptWaitsForConsentBeforeActivatingUpdate()
    {
        using BunitContext context = new();
        FakePwaUpdateService updates = new();
        context.Services.AddSingleton<IMarkazorPwaUpdateService>(updates);

        IRenderedComponent<PwaUpdatePrompt> component = context.Render<PwaUpdatePrompt>();

        component.WaitForAssertion(() =>
            Assert.Contains("A new version is ready", component.Markup, StringComparison.Ordinal));
        Assert.False(updates.Activated);

        component.Find("button").Click();

        component.WaitForAssertion(() => Assert.True(updates.Activated));
    }

    [Fact]
    public void PwaPromptRestoresButtonWhenActivationReturnsWithoutNavigation()
    {
        using BunitContext context = new();
        FakePwaUpdateService updates = new();
        context.Services.AddSingleton<IMarkazorPwaUpdateService>(updates);

        IRenderedComponent<PwaUpdatePrompt> component = context.Render<PwaUpdatePrompt>();

        component.WaitForAssertion(() =>
            Assert.Contains("A new version is ready", component.Markup, StringComparison.Ordinal));

        component.Find("button").Click();

        component.WaitForAssertion(() =>
        {
            Assert.True(updates.Activated);
            Assert.Equal("Reload", component.Find("button").TextContent.Trim());
        });
    }

    [Fact]
    public void PwaPromptShowsLoadingStateWhileActivationIsPending()
    {
        using BunitContext context = new();
        FakePwaUpdateService updates = new();
        context.Services.AddSingleton<IMarkazorPwaUpdateService>(updates);

        IRenderedComponent<PwaUpdatePrompt> component = context.Render<PwaUpdatePrompt>();

        component.WaitForAssertion(() =>
            Assert.Contains("A new version is ready", component.Markup, StringComparison.Ordinal));

        component.Find("button").Click();

        component.WaitForAssertion(() =>
        {
            AngleSharp.Dom.IElement button = component.Find("button");
            Assert.True(button.HasAttribute("disabled"));
            Assert.Equal("true", button.GetAttribute("aria-busy"));
            Assert.Contains("is-loading", button.GetAttribute("class"), StringComparison.Ordinal);
            Assert.Contains("Reloading...", button.TextContent, StringComparison.Ordinal);
            Assert.NotNull(component.Find(".markazor-update-spinner"));
            Assert.False(updates.Activated);
        });

        component.WaitForAssertion(() => Assert.True(updates.Activated));

        updates.CompleteActivation();

        component.WaitForAssertion(() =>
            Assert.Equal("Reload", component.Find("button").TextContent.Trim()));
    }

    [Fact]
    public void MarkdownEditorRendersOneArticleCanvasAndRecoverySurface()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        string editedMarkdown = string.Empty;

        IRenderedComponent<MarkazorMarkdownEditor> component = context.Render<MarkazorMarkdownEditor>(parameters => parameters
            .Add(static editor => editor.Value, "# Hello")
            .Add(static editor => editor.ValueChanged, value => editedMarkdown = value));

        Assert.Contains("Article tools", component.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Heading 1", component.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("More", component.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Bold", component.Markup, StringComparison.Ordinal);
        Assert.Contains("Insert block", component.Markup, StringComparison.Ordinal);
        Assert.Equal(5, component.FindAll(".markazor-markdown-toolbar button").Count);
        Assert.Contains("markazor-muya-host", component.Markup, StringComparison.Ordinal);
        Assert.Equal("# Hello", component.Find(".markazor-editor-textarea").GetAttribute("value"));

        component.Find(".markazor-editor-textarea").Input("Updated");

        Assert.Equal("Updated", editedMarkdown);
    }

    [Fact]
    public void MarkdownToolbarUsesNativeInsertAndClearsSearchWhenClosed()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var module = context.JSInterop.SetupModule("./_content/Markazor/markazor-markdown-editor.js");
        IRenderedComponent<MarkazorMarkdownEditor> component = context.Render<MarkazorMarkdownEditor>();

        component.Find("button[aria-label='Insert block']").Click();
        Assert.Single(module.Invocations["showInsertMenu"]);

        component.Find("button[aria-label='Find in article']").Click();
        Assert.True(component.Find("button[aria-label='Previous match']").HasAttribute("disabled"));
        Assert.True(component.Find("button[aria-label='Next match']").HasAttribute("disabled"));
        component.Find("input[aria-label='Find text']").Input("Word");
        Assert.False(component.Find("button[aria-label='Next match']").HasAttribute("disabled"));
        component.Find("input[aria-label='Find text']").KeyDown("Escape");
        Assert.Empty(component.FindAll(".markazor-editor-search"));
        Assert.Equal(string.Empty, module.Invocations["search"][^1].Arguments[1]);
    }

    [Fact]
    public async Task MarkdownEditorClearsSearchResultWhenArticleTextChanges()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var module = context.JSInterop.SetupModule("./_content/Markazor/markazor-markdown-editor.js");
        using JsonDocument initialResult = JsonDocument.Parse("""{"count":0,"index":-1}""");
        using JsonDocument updatedResult = JsonDocument.Parse("""{"count":1,"index":0}""");
        module.Setup<JsonElement>("search", invocation => invocation.Arguments[2] is null).SetResult(initialResult.RootElement);
        module.Setup<JsonElement>("search", invocation => invocation.Arguments[2] is "next").SetResult(updatedResult.RootElement);
        IRenderedComponent<MarkazorMarkdownEditor> component = context.Render<MarkazorMarkdownEditor>(parameters => parameters
            .Add(static editor => editor.Value, "Original text"));

        await component.Find(".markazor-editor-find").ClickAsync(new());
        await component.Find("input[aria-label='Find text']").InputAsync(new() { Value = "Word" });
        Assert.Equal("No matches", component.Find(".markazor-editor-search-count").TextContent);

        await component.InvokeAsync(() => component.Instance.NotifyEditorChanged("Original text with Word"));
        Assert.Empty(component.FindAll(".markazor-editor-search-count"));
        Assert.Equal("Word", component.Find("input[aria-label='Find text']").GetAttribute("value"));
        Assert.Empty(module.Invocations["setValue"]);

        await component.Find("button[aria-label='Next match']").ClickAsync(new());
        Assert.Equal("1 / 1", component.Find(".markazor-editor-search-count").TextContent);
    }

    [Fact]
    public async Task MarkdownEditorFlushesTheLatestBrowserValueBeforeSaving()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var module = context.JSInterop.SetupModule("./_content/Markazor/markazor-markdown-editor.js");
        module.Setup<string>("getValue", _ => true).SetResult("Latest browser text");
        string current = "Original text";
        IRenderedComponent<MarkazorMarkdownEditor> component = context.Render<MarkazorMarkdownEditor>(parameters => parameters
            .Add(static editor => editor.Value, current)
            .Add(static editor => editor.ValueChanged, value => current = value));

        await component.InvokeAsync(component.Instance.FlushAsync);

        Assert.Equal("Latest browser text", current);
    }

    [Fact]
    public async Task MarkdownEditorSendsPastedImagesThroughTheExistingUploadCallback()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        byte[]? uploaded = null;
        string? uploadedName = null;
        IRenderedComponent<MarkazorMarkdownEditor> component = context.Render<MarkazorMarkdownEditor>(parameters => parameters
            .Add(static editor => editor.ImageUploadRequested, async args =>
            {
                uploadedName = args.File.Name;
                uploaded = new byte[args.File.Size];
                using Stream stream = args.File.OpenReadStream();
                await stream.ReadExactlyAsync(uploaded).ConfigureAwait(false);
            }));

        await component.InvokeAsync(() => component.Instance.NotifyImageFile("clipboard.png", "image/png", [1, 2, 3]));

        Assert.Equal("clipboard.png", uploadedName);
        Assert.Equal([1, 2, 3], uploaded);
    }

    [Fact]
    public async Task MarkdownEditorIgnoresCallbacksFromThePreviousDocument()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        string current = "Current article";
        bool uploaded = false;
        IRenderedComponent<MarkazorMarkdownEditor> component = context.Render<MarkazorMarkdownEditor>(parameters => parameters
            .Add(static editor => editor.DocumentKey, "posts/current.md")
            .Add(static editor => editor.Value, current)
            .Add(static editor => editor.ValueChanged, value => current = value)
            .Add(static editor => editor.ImageUploadRequested, _ => uploaded = true));

        await component.InvokeAsync(() => component.Instance.NotifyEditorChanged("Previous article", "posts/previous.md"));
        await component.InvokeAsync(() => component.Instance.NotifyImageFile("old.png", "image/png", [1], "posts/previous.md"));

        Assert.Equal("Current article", current);
        Assert.False(uploaded);

        await component.InvokeAsync(() => component.Instance.NotifyEditorChanged("Current edit", "posts/current.md"));
        Assert.Equal("Current edit", current);
    }

    [Fact]
    public void MarkdownEditorRendersImageAssetControlsInsideToolbar()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        bool externalImageRequested = false;

        IRenderedComponent<MarkazorMarkdownEditor> component = context.Render<MarkazorMarkdownEditor>(parameters => parameters
            .Add(static editor => editor.Value, "# Hello")
            .Add(static editor => editor.ExternalImageRequested, () => externalImageRequested = true)
            .Add(static editor => editor.ImageUploadRequested, _ => { })
            .Add(static editor => editor.AcceptedImageTypes, "image/png,image/jpeg")
            .Add(static editor => editor.PendingAssetCount, 2));

        Assert.Contains("Insert image", component.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("From URL", component.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Upload local image", component.Markup, StringComparison.Ordinal);
        Assert.Contains("2 images to upload on save", component.Markup, StringComparison.Ordinal);
        Assert.Empty(component.FindAll(".markazor-asset-tools"));

        component.FindAll("button")
            .Single(button => string.Equals(button.TextContent.Trim(), "Image", StringComparison.Ordinal))
            .Click();

        Assert.Contains("From URL", component.Markup, StringComparison.Ordinal);
        Assert.Contains("Upload local image", component.Markup, StringComparison.Ordinal);
        Assert.Single(component.FindAll(".markazor-markdown-menu-backdrop"));
        Assert.Equal("image/png,image/jpeg", component.Find(".markazor-markdown-upload-button input").GetAttribute("accept"));
        Assert.Equal("Upload local image", component.Find(".markazor-markdown-upload-button span").TextContent.Trim());

        component.Find(".markazor-markdown-menu-backdrop").Click();

        Assert.DoesNotContain("From URL", component.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Upload local image", component.Markup, StringComparison.Ordinal);

        component.FindAll("button")
            .Single(button => string.Equals(button.TextContent.Trim(), "Image", StringComparison.Ordinal))
            .Click();
        component.FindAll("button")
            .Single(button => string.Equals(button.TextContent.Trim(), "From URL", StringComparison.Ordinal))
            .Click();

        Assert.True(externalImageRequested);
    }

    [Fact]
    public void SetupDisablesEditorWhenRepositoryDiagnosticsFail()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        FakeSession session = new();
        context.Services.AddSingleton<IMarkazorClientSession>(session);
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: false, canPush: false)));
        context.Services.AddSingleton<IMarkazorSettingsSyncService>(new FakeSettingsSyncService());

        IRenderedComponent<SetupPage> component = context.Render<SetupPage>();

        component.WaitForAssertion(() =>
        {
            Assert.Contains("cannot push", component.Markup, StringComparison.Ordinal);
            AngleSharp.Dom.IElement openWrite = component.FindAll("button")
                .Single(button => button.TextContent.Contains("Open Write", StringComparison.Ordinal));
            Assert.True(openWrite.HasAttribute("disabled"));
        });
    }

    [Fact]
    public void SetupShowsGitHubAppRegistrationGuide()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<IMarkazorClientSession>(new FakeSession());
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: false, canPush: false)));
        context.Services.AddSingleton<IMarkazorSettingsSyncService>(new FakeSettingsSyncService());

        IRenderedComponent<SetupPage> component = context.Render<SetupPage>();

        component.WaitForAssertion(() =>
        {
            Assert.Contains("GitHub App", component.Markup, StringComparison.Ordinal);
            Assert.Contains("https://github.com/settings/apps/new?name=Markazor%20repo", component.Markup, StringComparison.Ordinal);
            Assert.Contains("https://github.com/organizations/owner/settings/apps/new?name=Markazor%20repo", component.Markup, StringComparison.Ordinal);
            Assert.Contains("http://localhost/studio/setup/github-callback", component.Markup, StringComparison.Ordinal);
            Assert.Contains("callback_urls%5B%5D=http%3A%2F%2Flocalhost%2Fstudio%2Fsetup%2Fgithub-callback", component.Markup, StringComparison.Ordinal);
            Assert.Contains("setup_url=http%3A%2F%2Flocalhost%2Fstudio%2Fsetup", component.Markup, StringComparison.Ordinal);
            Assert.Contains("webhook_active=false", component.Markup, StringComparison.Ordinal);
            Assert.Contains("request_oauth_on_install=false", component.Markup, StringComparison.Ordinal);
            Assert.Contains("contents=write", component.Markup, StringComparison.Ordinal);
            Assert.Contains("Only select repositories", component.Find("#setup-authorize").TextContent, StringComparison.Ordinal);
            Assert.Contains("owner/repo", component.Find("#setup-authorize").TextContent, StringComparison.Ordinal);
            Assert.Contains("Client ID", component.Markup, StringComparison.Ordinal);
            Assert.Contains("GitHub App Client ID", component.Markup, StringComparison.Ordinal);
            Assert.Contains("Client secret", component.Markup, StringComparison.Ordinal);
            Assert.Contains("GITHUB_APP_CLIENT_SECRET", component.Markup, StringComparison.Ordinal);
            Assert.Equal(4, component.FindAll(".markazor-setup-step").Count);
            Assert.Contains("Environment variables", component.Find("#setup-secret").TextContent, StringComparison.Ordinal);
            Assert.Contains("MARKAZOR_AUTH_COOKIE_SECRET", component.Markup, StringComparison.Ordinal);
            Assert.Contains("Open Settings", component.Markup, StringComparison.Ordinal);
            Assert.DoesNotContain(component.FindAll("button"), button => button.TextContent.Trim() == "Save Settings");
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SetupAndSettingsRestoreSignInBeforeRepositoryIsConfigured(bool openSettings)
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        FakeSession session = CreateUnconfiguredSession(restoreSession: true);
        FakeDiagnosticsService diagnostics = new(CreateDiagnostics(ready: true, canPush: true));
        context.Services.AddSingleton<IMarkazorClientSession>(session);
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(diagnostics);
        context.Services.AddSingleton<IMarkazorSettingsSyncService>(new FakeSettingsSyncService());

        if (openSettings)
        {
            IRenderedComponent<StudioSettingsPanel> component = context.Render<StudioSettingsPanel>();
            component.WaitForAssertion(() => Assert.Contains("Public Settings", component.Markup, StringComparison.Ordinal));
        }
        else
        {
            IRenderedComponent<SetupPage> component = context.Render<SetupPage>();
            component.WaitForAssertion(() =>
            {
                Assert.False(component.FindAll("button").Single(button => button.TextContent.Trim() == "Open Settings").HasAttribute("disabled"));
                Assert.True(component.FindAll("button").Single(button => button.TextContent.Trim() == "Open Write").HasAttribute("disabled"));
            });
        }

        Assert.True(session.IsAuthenticated);
        Assert.True(session.GetAccessTokenCount > 0);
        Assert.Equal(0, diagnostics.RunCount);
    }

    [Fact]
    public void SetupRemembersClientIdForAuthorizationAndSettings()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        BunitJSModuleInterop module = context.JSInterop.SetupModule("./_content/Markazor/markazor-setup.js");
        JSRuntimeInvocationHandler<string> rememberedClientId = module.Setup<string>("getLocalValue", "clientId");
        rememberedClientId.SetResult("remembered-client");
        FakeSession session = CreateUnconfiguredSession(restoreSession: true);
        context.Services.AddSingleton<IMarkazorClientSession>(session);
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: true, canPush: true)));
        context.Services.AddSingleton<IMarkazorSettingsSyncService>(new FakeSettingsSyncService());

        IRenderedComponent<SetupPage> setup = context.Render<SetupPage>();
        setup.WaitForAssertion(() => Assert.Equal("remembered-client", GetInput(setup, "GitHub App Client ID").GetAttribute("value")));
        SetInput(setup, "GitHub App Client ID", " edited-client ");
        setup.FindAll("button").Single(button => button.TextContent.Trim() == "Authorize again").Click();
        setup.WaitForAssertion(() =>
        {
            Assert.Equal("edited-client", session.LastAuthorizationRequest?.ClientId);
            Assert.Contains(module.Invocations["setLocalValue"], invocation =>
                invocation.Arguments.SequenceEqual(new object?[] { "clientId", "edited-client" }));
        });

        rememberedClientId.SetResult("edited-client");
        IRenderedComponent<StudioSettingsPanel> settings = context.Render<StudioSettingsPanel>();
        settings.WaitForAssertion(() =>
        {
            Assert.Equal("edited-client", GetInput(settings, "GitHub App Client ID").GetAttribute("value"));
            Assert.Equal("main", GetInput(settings, "Default Branch").GetAttribute("value"));
            Assert.Contains("http://localhost/", settings.Find("textarea").GetAttribute("value"), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void SetupRechecksSecretWithoutDiscardingClientId()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        FakeSession session = CreateUnconfiguredSession();
        session.SetupStatus = session.SetupStatus! with
        {
            MissingSettings = [.. session.SetupStatus!.MissingSettings, "GITHUB_APP_CLIENT_SECRET"],
        };
        context.Services.AddSingleton<IMarkazorClientSession>(session);
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: true, canPush: true)));
        IRenderedComponent<SetupPage> component = context.Render<SetupPage>();

        SetInput(component, "GitHub App Client ID", "bootstrap-client");
        Assert.True(component.FindAll("button").Single(button => button.TextContent.Trim() == "Authorize GitHub").HasAttribute("disabled"));
        session.SetupStatus = session.SetupStatus! with
        {
            MissingSettings = ["github.clientId", "repository.owner", "repository.name"],
        };
        component.FindAll("button").Single(button => button.TextContent.Trim() == "Check again").Click();

        component.WaitForAssertion(() =>
        {
            Assert.Equal("bootstrap-client", GetInput(component, "GitHub App Client ID").GetAttribute("value"));
            Assert.Contains("Secret found", component.Find("#setup-secret").TextContent, StringComparison.Ordinal);
            Assert.False(component.FindAll("button").Single(button => button.TextContent.Trim() == "Authorize GitHub").HasAttribute("disabled"));
            Assert.Contains("Step 3 of 4", component.Markup, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void SetupUsesDeployedClientIdInsteadOfAnOldBrowserValue()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        BunitJSModuleInterop module = context.JSInterop.SetupModule("./_content/Markazor/markazor-setup.js");
        module.Setup<string>("getLocalValue", "clientId").SetResult("old-client");
        context.Services.AddSingleton<IMarkazorClientSession>(new FakeSession(isAuthenticated: false));
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: true, canPush: true)));

        IRenderedComponent<SetupPage> component = context.Render<SetupPage>();
        component.WaitForAssertion(() => Assert.Equal("client-id", GetInput(component, "GitHub App Client ID").GetAttribute("value")));
    }

    [Fact]
    public void StudioSetupIsAvailableBeforeAuthorizationAndEnvironmentConfiguration()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<IMarkazorClientSession>(new FakeSession(
            isAuthenticated: false,
            missingSettings: ["GITHUB_APP_CLIENT_SECRET"]));
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: false, canPush: false)));
        context.Services.AddSingleton<IMarkazorPwaUpdateService>(new FakePwaUpdateService());
        context.Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>()
            .NavigateTo("/studio/setup");

        IRenderedComponent<StudioLayout> component = context.Render<StudioLayout>(parameters => parameters
            .Add(static item => item.Body, builder =>
            {
                builder.OpenComponent<SetupPage>(0);
                builder.CloseComponent();
            }));

        component.WaitForAssertion(() =>
        {
            Assert.Equal("Setup", component.Find("h1").TextContent);
            Assert.Equal("page", component.Find("a[href='/studio/setup']").GetAttribute("aria-current"));
            Assert.Null(component.Find("a[href='/studio/settings']").GetAttribute("aria-current"));
            Assert.Contains("Create App", component.Markup, StringComparison.Ordinal);
            Assert.Contains("GitHub App Client ID", component.Markup, StringComparison.Ordinal);
            Assert.Contains("GITHUB_APP_CLIENT_SECRET", component.Markup, StringComparison.Ordinal);
            Assert.Single(component.FindAll("main#studio-content"));
            Assert.Equal("#studio-content", component.Find(".markazor-skip-link").GetAttribute("href"));
        });
    }

    [Fact]
    public void GitHubCallbackReturnsToStudioSetupAfterAuthorization()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<IMarkazorClientSession>(new FakeSession());
        Microsoft.AspNetCore.Components.NavigationManager navigation =
            context.Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();
        navigation.NavigateTo("/studio/setup/github-callback?code=code-1&state=state-1");

        IRenderedComponent<GitHubCallbackPage> component = context.Render<GitHubCallbackPage>();

        component.WaitForAssertion(() =>
            Assert.Equal("http://localhost/studio/setup?auth=github", navigation.Uri));
    }

    [Fact]
    public void GitHubCallbackOffersReturnToSetupWhenSignInIsCancelled()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<IMarkazorClientSession>(new FakeSession(isAuthenticated: false));
        context.Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>()
            .NavigateTo("/studio/setup/github-callback?error=access_denied");

        IRenderedComponent<GitHubCallbackPage> component = context.Render<GitHubCallbackPage>();

        Assert.Equal("/studio/setup", component.Find("a").GetAttribute("href"));
        Assert.Contains("try again", component.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsRoutesSignedOutSetupGapsBackToSetup()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<IMarkazorClientSession>(new FakeSession(
            isAuthenticated: false,
            missingSettings: ["GITHUB_APP_CLIENT_SECRET"]));
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: true, canPush: true)));
        context.Services.AddSingleton<IMarkazorSettingsSyncService>(new FakeSettingsSyncService());

        IRenderedComponent<StudioSettingsPanel> component = context.Render<StudioSettingsPanel>();

        component.WaitForAssertion(() =>
        {
            Assert.Contains("Setup Required", component.Markup, StringComparison.Ordinal);
            Assert.Contains("Open Setup", component.Markup, StringComparison.Ordinal);
            Assert.DoesNotContain("Authorize GitHub", component.Markup, StringComparison.Ordinal);
            Assert.DoesNotContain("Public Settings", component.Markup, StringComparison.Ordinal);
            Assert.DoesNotContain("Repository Diagnostics", component.Markup, StringComparison.Ordinal);
            Assert.DoesNotContain("Deployment Workflow", component.Markup, StringComparison.Ordinal);
        });

        component.FindAll("button")
            .Single(button => string.Equals(button.TextContent.Trim(), "Open Setup", StringComparison.Ordinal))
            .Click();

        Assert.Equal("http://localhost/studio/setup",
            context.Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().Uri);
    }

    [Fact]
    public void SettingsShowsAuthorizationWhenSetupIsCompleteButSignedOut()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<IMarkazorClientSession>(new FakeSession(isAuthenticated: false));
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: true, canPush: true)));
        context.Services.AddSingleton<IMarkazorSettingsSyncService>(new FakeSettingsSyncService());

        IRenderedComponent<StudioSettingsPanel> component = context.Render<StudioSettingsPanel>();

        component.WaitForAssertion(() =>
        {
            Assert.Contains("GitHub Authorization", component.Markup, StringComparison.Ordinal);
            Assert.Contains("Authorize GitHub", component.Markup, StringComparison.Ordinal);
            Assert.DoesNotContain("Public Settings", component.Markup, StringComparison.Ordinal);
            Assert.DoesNotContain("Repository Diagnostics", component.Markup, StringComparison.Ordinal);
            Assert.DoesNotContain("Deployment Workflow", component.Markup, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void SettingsShowsApiTimeoutInsteadOfStayingLoading()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<IMarkazorClientSession>(
            new FakeSession(loadSetupException: new TaskCanceledException("Timed out")));
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: true, canPush: true)));
        context.Services.AddSingleton<IMarkazorSettingsSyncService>(new FakeSettingsSyncService());

        IRenderedComponent<StudioSettingsPanel> component = context.Render<StudioSettingsPanel>();

        component.WaitForAssertion(() =>
        {
            Assert.Contains("The Markazor API did not respond before the request timed out.", component.Markup, StringComparison.Ordinal);
            Assert.DoesNotContain("Loading settings status", component.Markup, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SettingsSavesEditedPublicSettings(bool unchanged)
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        FakeSession session = new();
        FakeSettingsSyncService settingsSync = new();
        if (unchanged)
        {
            settingsSync.NextSave = new(true, null, null, Version: new(new("edited-owner", "edited-repo", "trunk"), "saved", null));
        }
        context.Services.AddSingleton<IMarkazorClientSession>(session);
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: true, canPush: true)));
        context.Services.AddSingleton<IMarkazorDeploymentService>(new FakeDeployments());
        context.Services.AddSingleton<IMarkazorSettingsSyncService>(settingsSync);

        IRenderedComponent<StudioSettingsPanel> component = context.Render<StudioSettingsPanel>();

        component.WaitForAssertion(() =>
        {
            Assert.Contains("Public Settings", component.Markup, StringComparison.Ordinal);
            Assert.Contains("Not saved", component.Markup, StringComparison.Ordinal);
            Assert.Equal(string.Empty, GetInput(component, "Site Title").GetAttribute("value") ?? string.Empty);
            Assert.Equal(string.Empty, GetInput(component, "Repository Owner").GetAttribute("value") ?? string.Empty);
        });

        SetTextarea(component, "Site Base URLs", "https://site.example.test/\nhttps://www.example.test/");
        SetInput(component, "Site Title", "Edited Site");
        SetTextarea(component, "Site Description", "Edited site description.");
        Assert.Contains("Site Icon", component.Markup, StringComparison.Ordinal);
        Assert.Equal("image/png", component.Find(".markazor-site-icon-field input").GetAttribute("accept"));
        SetInput(component, "GitHub App Client ID", "edited-client");
        SetInput(component, "Repository Owner", "edited-owner");
        SetInput(component, "Repository Name", "edited-repo");
        SetInput(component, "Default Branch", "trunk");
        component.FindAll("button")
            .Single(button => string.Equals(button.TextContent.Trim(), "Save Settings", StringComparison.Ordinal))
            .Click();

        component.WaitForAssertion(() =>
        {
            MarkazorSiteSettings saved = Assert.IsType<MarkazorSiteSettings>(settingsSync.LastSettings);
            Assert.Equal(!unchanged, component.Markup.Contains("https://github.com/edited-owner/edited-repo/commit/commit-sha", StringComparison.Ordinal));
            Assert.Equal(!unchanged, component.Markup.Contains("Check deployment", StringComparison.Ordinal));
            Assert.Equal("Edited Site", saved.Site.Name);
            Assert.Equal("Edited site description.", saved.Site.Description);
            Assert.Equal([new Uri("https://site.example.test/"), new Uri("https://www.example.test/")], saved.Site.BaseUrls);
            Assert.Equal("edited-client", saved.GitHub.ClientId);
            Assert.Equal("edited-owner", saved.Repository.Owner);
            Assert.Equal("edited-repo", saved.Repository.Name);
            Assert.Equal("trunk", saved.Repository.DefaultBranch);
            Assert.Equal("Saved", component.Find(".markazor-section-header .markazor-status-pill").TextContent);
            Assert.Empty(component.FindAll(".markazor-warning"));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SettingsLoadsGitHubAndKeepsLocalEditsUntilConflictIsResolved(bool useRemote)
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        FakeSession session = new();
        MarkazorRepositoryStatus target = session.SetupStatus!.Repository;
        MarkazorSettingsVersion first = new(target, "v1", "icon1");
        MarkazorSettingsVersion latest = new(target, "v2", "icon2");
        MarkazorSiteSettings remote = new()
        {
            Site = new() { Name = "Loaded from GitHub", Description = "Remote text", BaseUrls = [new Uri("https://site.example/")] },
            GitHub = new() { ClientId = "test-client" },
        };
        FakeSettingsSyncService sync = new()
        {
            Loaded = new(true, null, null, Version: first, Settings: remote),
            NextSave = new(false, null, "Changed on GitHub", MarkazorGitHubClientResultKind.Conflict, latest,
                new MarkazorSiteSettings { Site = new() { Name = "New remote title" } }),
        };
        context.Services.AddSingleton<IMarkazorClientSession>(session);
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: true, canPush: true)));
        context.Services.AddSingleton<IMarkazorDeploymentService>(new FakeDeployments());
        context.Services.AddSingleton<IMarkazorSettingsSyncService>(sync);
        IRenderedComponent<StudioSettingsPanel> component = context.Render<StudioSettingsPanel>();
        component.WaitForAssertion(() => Assert.Equal("Loaded from GitHub", GetInput(component, "Site Title").GetAttribute("value")));
        SetInput(component, "Site Title", "My title");
        component.FindAll("button").Single(button => button.TextContent.Trim() == "Save Settings").Click();

        Assert.Equal(first, sync.LastVersion);
        Assert.Equal("My title", GetInput(component, "Site Title").GetAttribute("value"));
        Assert.Contains("New remote title", component.Find(".markazor-conflict").TextContent, StringComparison.Ordinal);
        Assert.True(component.FindAll("button").Single(button => button.TextContent.Trim() == "Save Settings").HasAttribute("disabled"));
        component.FindAll("button").Single(button => button.TextContent.Trim() ==
            (useRemote ? "Use GitHub settings" : "Keep my edits for review")).Click();
        Assert.Empty(component.FindAll(".markazor-conflict"));
        Assert.Equal(useRemote ? "New remote title" : "My title", GetInput(component, "Site Title").GetAttribute("value"));
        if (!useRemote)
        {
            component.FindAll("button").Single(button => button.TextContent.Trim() == "Save Settings").Click();
            Assert.Equal(latest, sync.LastVersion);
        }
    }

    [Fact]
    public void EditorRequiresGitHubBeforeShowingBuildIndexContent()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        FakeSession session = new(isAuthenticated: false);
        FakeCatalog catalog = new(
            [ContentEntry("posts/build-only.md", "Build only", isDraft: false, sha: null, existsOnGitHub: false)]);
        FakeEditor editor = new();
        context.Services.AddSingleton<IMarkazorClientSession>(session);
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: true, canPush: true)));
        context.Services.AddSingleton<IMarkazorSettingsSyncService>(new FakeSettingsSyncService());
        context.Services.AddSingleton<IMarkazorContentCatalog>(catalog);
        context.Services.AddSingleton<IMarkazorMarkdownImages, MarkazorMarkdownImages>();
        context.Services.AddSingleton<IMarkazorEditorService>(editor);

        IRenderedComponent<StudioWriterPanel> component = context.Render<StudioWriterPanel>();

        component.WaitForAssertion(() =>
        {
            Assert.Contains("GitHub authorization is required.", component.Markup, StringComparison.Ordinal);
            Assert.Contains("GitHub required", component.Markup, StringComparison.Ordinal);
            Assert.Contains("Connect GitHub in Setup to load your content.", component.Markup, StringComparison.Ordinal);
            Assert.Empty(component.FindAll(".markazor-document-state"));
            Assert.Empty(component.FindAll(".markazor-authoring-grid"));
            Assert.DoesNotContain("posts/build-only.md", component.Markup, StringComparison.Ordinal);
            Assert.DoesNotContain("Build index", component.Markup, StringComparison.Ordinal);
        });
    }

    private static IRenderedComponent<StudioWriterPanel> RenderWriter(
        BunitContext context, FakeEditor editor, FakeCatalog? catalog = null, FakeSession? session = null)
    {
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<IMarkazorDeploymentService>(new FakeDeployments());
        context.Services.AddSingleton<IMarkazorClientSession>(session ?? new FakeSession());
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: true, canPush: true)));
        context.Services.AddSingleton<IMarkazorContentCatalog>(catalog ?? new FakeCatalog());
        context.Services.AddSingleton<IMarkazorMarkdownImages, MarkazorMarkdownImages>();
        context.Services.AddSingleton<IMarkazorEditorService>(editor);
        IRenderedComponent<StudioWriterPanel> component = context.Render<StudioWriterPanel>();
        component.WaitForAssertion(() => Assert.NotEmpty(component.FindAll(".markazor-document-actions")));
        return component;
    }

    private static AngleSharp.Dom.IElement WriterButton(IRenderedComponent<StudioWriterPanel> component, string label) =>
        component.FindAll("button").Single(button => button.TextContent.Trim() == label);

    [Fact]
    public void DeploymentChecksNeverReplaceANewerResultOrWriteAnotherCommit()
    {
        using BunitContext context = new();
        FakeDeployments deployments = new();
        context.Services.AddSingleton<IMarkazorDeploymentService>(deployments);
        TaskCompletionSource<MarkazorDeploymentState> slow = new(TaskCreationOptions.RunContinuationsAsynchronously);
        deployments.Results.Enqueue(slow.Task);
        deployments.Results.Enqueue(Task.FromResult(MarkazorDeploymentState.Failed));
        deployments.Results.Enqueue(Task.FromResult(MarkazorDeploymentState.Live));
        MarkazorSiteCommit commit = new(new("owner", "blog", "prod"), "old-sha", true, null);
        IRenderedComponent<StudioDeploymentStatus> status = context.Render<StudioDeploymentStatus>(
            parameters => parameters.Add(panel => panel.Commit, commit));
        Assert.Contains("Checking deployment", status.Markup, StringComparison.Ordinal);
        status.Render(parameters => parameters.Add(panel => panel.Commit, commit with { Sha = "new-sha" }));
        Assert.Contains("workflow failed", status.Markup, StringComparison.Ordinal);
        slow.SetResult(MarkazorDeploymentState.Live);
        status.WaitForAssertion(() => Assert.True(status.RenderCount >= 3));
        Assert.Contains("workflow failed", status.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("old-sha", status.Markup, StringComparison.Ordinal);
        Assert.Equal("https://github.com/owner/blog/commit/new-sha", status.Find("a").GetAttribute("href"));
        Assert.Contains("https://github.com/owner/blog/actions", status.Markup, StringComparison.Ordinal);
        status.Find("button").Click();
        Assert.Contains("Live on the production site", status.Markup, StringComparison.Ordinal);
        Assert.Equal(["old-sha", "new-sha", "new-sha"], deployments.Checked.Select(item => item.Sha));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyPublicChangesOfferDeploymentChecks(bool draft)
    {
        using BunitContext context = new();
        context.JSInterop.Setup<bool>("confirm", _ => true).SetResult(true);
        string path = draft ? "drafts/one.md" : "posts/one.md";
        FakeEditor editor = new()
        {
            SaveSucceeds = true,
            WriteCommit = "save-commit",
            NextDelete = new(true, null, CommitSha: "delete-commit"),
        };
        IRenderedComponent<StudioWriterPanel> component = RenderWriter(context, editor,
            new FakeCatalog([ContentEntry(path, "One", draft, "draft-sha")]));
        WriterButton(component, "Save").Click();

        Assert.Contains("https://github.com/owner/repo/commit/save-commit", component.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("/commit/saved-sha", component.Markup, StringComparison.Ordinal);
        Assert.Equal(!draft, component.Markup.Contains("Check deployment", StringComparison.Ordinal));
        WriterButton(component, "Delete").Click();
        Assert.Contains("https://github.com/owner/repo/commit/delete-commit", component.Markup, StringComparison.Ordinal);
        Assert.Equal(!draft, component.Markup.Contains("Open Actions", StringComparison.Ordinal));
    }

    private sealed class FakeDeployments : IMarkazorDeploymentService
    {
        public List<MarkazorSiteCommit> Checked { get; } = [];

        public Queue<Task<MarkazorDeploymentState>> Results { get; } = new();

        public Task<MarkazorDeploymentState> CheckAsync(MarkazorSiteCommit commit, CancellationToken cancellationToken = default)
        {
            Checked.Add(commit);
            return Results.TryDequeue(out Task<MarkazorDeploymentState>? result)
                ? result
                : Task.FromResult(MarkazorDeploymentState.Unknown);
        }
    }

    private static readonly string[] RecoveryExtraMetadata = ["custom: retained"];
    private static readonly string[] RecoveryPendingImages = ["drafts/assets/one.png"];
    private const string RecoveryModule = "./_content/Markazor/markazor-draft-recovery.js";
    private const string RecoveryList = """
        [{"id":"tab-a","revision":7,"path":"drafts/hello.md","title":"From this browser","savedAtUtc":"2026-06-05T12:23:45Z","missingImages":0}]
        """;

    private static string RecoveryJson(string? sha, bool withImage = false) => JsonSerializer.Serialize(new
    {
        path = "drafts/hello.md",
        sha,
        isNew = sha is null,
        body = withImage ? "Local text ![A](../drafts/assets/one.png)" : "Local text",
        title = "Recovered title",
        slug = "restored",
        tags = "one, two",
        category = "Notes",
        summary = "Unsubmitted description",
        publishedAt = "2026-06-01T00:00:00Z",
        additionalFrontMatterLines = RecoveryExtraMetadata,
        pendingImages = withImage ? RecoveryPendingImages : Array.Empty<string>(),
    });

    [Fact]
    public void ChangingGitHubAccountSeparatesLocalCopiesAndBlocksWritesFromTheOldEditor()
    {
        using BunitContext context = new();
        var storage = context.JSInterop.SetupModule(RecoveryModule);
        storage.Setup<string>("listDrafts", call => Equals(call.Arguments[0], "12\nowner\nrepo\nmain")).SetResult(RecoveryList);
        storage.Setup<string>("listDrafts", call => Equals(call.Arguments[0], "34\nowner\nrepo\nmain")).SetResult("[]");
        FakeSession session = new() { GitHubAccountId = 12 };
        IRenderedComponent<StudioWriterPanel> component = RenderWriter(context, new FakeEditor(), session: session);
        Assert.Single(component.FindAll(".markazor-recovery-row"));

        session.GitHubAccountId = 34;
        WriterButton(component, "Refresh").Click();
        Assert.Empty(component.FindAll(".markazor-recovery-row"));
        Assert.True(WriterButton(component, "Save").HasAttribute("disabled"));
        Assert.True(WriterButton(component, "Delete").HasAttribute("disabled"));
        Assert.Contains("another account", component.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AccountChangeNeverDeletesThePreviousAccountsSavedCopy()
    {
        using BunitContext context = new();
        context.JSInterop.Setup<bool>("confirm", _ => true).SetResult(true);
        var storage = context.JSInterop.SetupModule(RecoveryModule);
        storage.Setup<string>("listDrafts", _ => true).SetResult("[]");
        storage.Setup<string>("saveDraft", _ => true).SetResult("saved");
        storage.Setup<bool>("removeDraft", _ => true).SetResult(true);
        FakeSession session = new() { GitHubAccountId = 12 };
        IRenderedComponent<StudioWriterPanel> component = RenderWriter(context, new FakeEditor(), session: session);
        await GetMetadataInput(component, "Title").InputAsync(new() { Value = "First account" });
        component.WaitForAssertion(() => Assert.Single(component.FindAll(".markazor-local-save")), TimeSpan.FromSeconds(3));
        Assert.Equal("12\nowner\nrepo\nmain", Assert.Single(storage.Invocations["saveDraft"]).Arguments[0]);

        session.GitHubAccountId = 34;
        await WriterButton(component, "Refresh").ClickAsync(new());
        await WriterButton(component, "New Draft").ClickAsync(new());
        component.WaitForAssertion(() =>
            Assert.Equal("34\nowner\nrepo\nmain", storage.Invocations["saveDraft"][^1].Arguments[0]), TimeSpan.FromSeconds(3));

        Assert.DoesNotContain(storage.Invocations, invocation => invocation.Identifier == "removeDraft");
    }

    [Fact]
    public async Task TemporaryIdentityFailurePausesEditsUntilTheOriginalAccountIsVerified()
    {
        using BunitContext context = new();
        var storage = context.JSInterop.SetupModule(RecoveryModule);
        storage.Setup<string>("listDrafts", _ => true).SetResult("[]");
        storage.Setup<string>("saveDraft", _ => true).SetResult("saved");
        FakeSession session = new() { GitHubAccountId = 12 };
        IRenderedComponent<StudioWriterPanel> component = RenderWriter(context, new FakeEditor(), session: session);

        session.GitHubAccountId = null;
        await WriterButton(component, "Refresh").ClickAsync(new());
        await GetMetadataInput(component, "Title").InputAsync(new() { Value = "Kept in the editor" });
        Assert.Contains("Local recovery is paused", component.Markup, StringComparison.Ordinal);
        Assert.True(WriterButton(component, "Save").HasAttribute("disabled"));
        Assert.True(WriterButton(component, "Publish").HasAttribute("disabled"));
        Assert.True(WriterButton(component, "Delete").HasAttribute("disabled"));

        session.GitHubAccountId = 12;
        await WriterButton(component, "Refresh").ClickAsync(new());
        component.WaitForAssertion(() => Assert.Single(component.FindAll(".markazor-local-save")), TimeSpan.FromSeconds(3));
        Assert.False(WriterButton(component, "Save").HasAttribute("disabled"));
        var copy = Assert.Single(storage.Invocations["saveDraft"]);
        Assert.Equal("12\nowner\nrepo\nmain", copy.Arguments[0]);
        Assert.Contains("Kept in the editor", Assert.IsType<string>(copy.Arguments[3]), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RestoreAndDiscardRejectOutdatedBrowserCopies(bool restore)
    {
        using BunitContext context = new();
        var storage = context.JSInterop.SetupModule(RecoveryModule);
        storage.Setup<string>("listDrafts", _ => true).SetResult(RecoveryList);
        storage.Setup<string?>("readDraft", _ => true).SetResult(null);
        storage.Setup<bool>("removeDraft", _ => true).SetResult(false);
        context.JSInterop.Setup<bool>("confirm", _ => true).SetResult(true);
        FakeEditor editor = new();
        IRenderedComponent<StudioWriterPanel> component = RenderWriter(context, editor, session: new() { GitHubAccountId = 123 });

        WriterButton(component, restore ? "Restore" : "Discard copy").Click();
        Assert.Contains("changed in another tab", component.Markup, StringComparison.Ordinal);
        Assert.Equal("Draft body", component.Find(".markazor-editor-textarea").GetAttribute("value"));
        Assert.Null(editor.LastSavedPath);
        Assert.Equal(2, storage.Invocations["listDrafts"].Count);
    }

    [Fact]
    public async Task AutosaveTracksNewDraftWhilePathAndTitleChangeAndCleansOnlyTheSavedVersion()
    {
        using BunitContext context = new();
        var storage = context.JSInterop.SetupModule(RecoveryModule);
        storage.Setup<string>("listDrafts", _ => true).SetResult("[]");
        storage.Setup<string>("saveDraft", _ => true).SetResult("saved");
        storage.Setup<bool>("removeDraft", _ => true).SetResult(true);
        FakeEditor editor = new() { SaveSucceeds = true };
        IRenderedComponent<StudioWriterPanel> component = RenderWriter(context, editor, session: new() { GitHubAccountId = 123 });

        await WriterButton(component, "New Draft").ClickAsync(new());
        component.WaitForAssertion(() => Assert.Single(component.FindAll(".markazor-local-save")), TimeSpan.FromSeconds(3));
        var initial = Assert.Single(storage.Invocations["saveDraft"]);
        await GetMetadataInput(component, "Title").InputAsync(new() { Value = "New title" });
        await GetMetadataInput(component, "Path").InputAsync(new() { Value = "drafts/custom.md" });
        await GetMetadataInput(component, "Category").InputAsync(new() { Value = "生活" });
        await component.Find(".markazor-editor-textarea").InputAsync(new() { Value = "Written in the browser" });
        component.WaitForAssertion(() =>
        {
            Assert.Single(component.FindAll(".markazor-local-save"));
            Assert.Contains("Written in the browser", Assert.IsType<string>(storage.Invocations["saveDraft"][^1].Arguments[3]), StringComparison.Ordinal);
        }, TimeSpan.FromSeconds(3));
        var latest = storage.Invocations["saveDraft"][^1];
        Assert.Equal("123\nowner\nrepo\nmain", latest.Arguments[0]);
        Assert.Equal(initial.Arguments[1], latest.Arguments[1]);
        Assert.NotEqual(initial.Arguments[2], latest.Arguments[2]);
        using JsonDocument json = JsonDocument.Parse(Assert.IsType<string>(latest.Arguments[3]));
        Assert.Equal("drafts/custom.md", json.RootElement.GetProperty("path").GetString());
        Assert.Equal("New title", json.RootElement.GetProperty("title").GetString());
        Assert.Equal("生活", json.RootElement.GetProperty("category").GetString());
        Assert.Equal("Written in the browser", json.RootElement.GetProperty("body").GetString());
        Assert.Null(editor.LastSavedPath);

        await WriterButton(component, "Save").ClickAsync(new());
        Assert.Equal("drafts/custom.md", editor.LastSavedPath);
        Assert.Equal(latest.Arguments.Take(3), Assert.Single(storage.Invocations["removeDraft"]).Arguments);
    }

    [Theory]
    [InlineData("draft-sha", false)]
    [InlineData("older", true)]
    public void RestoredExistingDraftComparesTheRemoteRevisionBeforeSaving(string sha, bool changed)
    {
        using BunitContext context = new();
        var storage = context.JSInterop.SetupModule(RecoveryModule);
        storage.Setup<string>("listDrafts", _ => true).SetResult(RecoveryList);
        storage.Setup<string>("readDraft", _ => true).SetResult(RecoveryJson(sha));
        storage.Setup<bool>("removeDraft", _ => true).SetResult(true);
        FakeEditor editor = new() { SaveSucceeds = true };
        IRenderedComponent<StudioWriterPanel> component = RenderWriter(context, editor, session: new() { GitHubAccountId = 123 });
        Assert.Contains("From this browser", component.Markup, StringComparison.Ordinal);
        WriterButton(component, "Restore").Click();

        Assert.Null(editor.LastSavedPath);
        Assert.Equal("Recovered title", GetMetadataInput(component, "Title").GetAttribute("value"));
        Assert.Equal("Local text", component.Find(".markazor-editor-textarea").GetAttribute("value"));
        Assert.Contains("Unsaved", component.Find(".markazor-document-state").TextContent, StringComparison.Ordinal);
        Assert.Equal(changed, WriterButton(component, "Save").HasAttribute("disabled"));
        if (changed)
        {
            Assert.Contains("Draft body", component.Find(".markazor-conflict").TextContent, StringComparison.Ordinal);
        }

        WriterButton(component, changed ? "Save editor over latest" : "Save").Click();
        Assert.Equal("draft-sha", editor.LastSavedSha);
        Assert.Contains("custom: retained", editor.LastSavedMarkdown, StringComparison.Ordinal);
        Assert.Contains("Local text", editor.LastSavedMarkdown, StringComparison.Ordinal);
        Assert.Equal(7, Assert.Single(storage.Invocations["removeDraft"]).Arguments[2]);
    }

    [Fact]
    public void MissingRecoveredImageRequiresRemovalOrReinsertion()
    {
        using BunitContext context = new();
        var storage = context.JSInterop.SetupModule(RecoveryModule);
        storage.Setup<string>("listDrafts", _ => true).SetResult(RecoveryList);
        storage.Setup<string>("readDraft", _ => true).SetResult(RecoveryJson("draft-sha", withImage: true));
        storage.Setup<byte[]>("readImage", _ => true).SetResult([]);
        var markdown = context.JSInterop.SetupModule("./_content/Markazor/markazor-markdown-editor.js");
        markdown.Setup<string[]>("getImageUrls", call => call.Arguments[0]?.ToString()?.Contains("one.png", StringComparison.Ordinal) == true)
            .SetResult(["../drafts/assets/one.png"]);
        markdown.Setup<string[]>("getImageUrls", call => call.Arguments[0]?.ToString() == "Removed").SetResult([]);
        IRenderedComponent<StudioWriterPanel> component = RenderWriter(context, new FakeEditor(), session: new() { GitHubAccountId = 123 });

        WriterButton(component, "Restore").Click();
        Assert.Contains("Missing local images", component.Markup, StringComparison.Ordinal);
        Assert.True(WriterButton(component, "Save").HasAttribute("disabled"));
        component.Find(".markazor-editor-textarea").Input("Removed");
        Assert.False(WriterButton(component, "Save").HasAttribute("disabled"));
    }

    [Fact]
    public void LocalQuotaFailureNeverReportsSuccessfulAutosave()
    {
        using BunitContext context = new();
        var storage = context.JSInterop.SetupModule(RecoveryModule);
        storage.Setup<string>("listDrafts", _ => true).SetResult("[]");
        storage.Setup<string>("saveDraft", _ => true).SetResult("quota");
        FakeEditor editor = new();
        IRenderedComponent<StudioWriterPanel> component = RenderWriter(context, editor, session: new() { GitHubAccountId = 123 });
        GetMetadataInput(component, "Title").Input("Local title");
        component.WaitForAssertion(() => Assert.Contains("storage is full", component.Markup, StringComparison.Ordinal), TimeSpan.FromSeconds(3));
        Assert.Empty(component.FindAll(".markazor-local-save"));
        Assert.Null(editor.LastSavedPath);
        Assert.Equal("Local title", GetMetadataInput(component, "Title").GetAttribute("value"));
    }

    [Fact]
    public async Task NewInputDuringPublishRemainsInAnIndependentLocalDraft()
    {
        using BunitContext context = new();
        var storage = context.JSInterop.SetupModule(RecoveryModule);
        storage.Setup<string>("listDrafts", _ => true).SetResult("[]");
        storage.Setup<string>("saveDraft", _ => true).SetResult("saved");
        TaskCompletionSource<MarkazorEditorOperationResult<MarkazorEditorDocument>> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeEditor editor = new() { PublishTask = response.Task };
        IRenderedComponent<StudioWriterPanel> component = RenderWriter(context, editor, session: new() { GitHubAccountId = 123 });
        var field = component.FindComponent<MarkazorMarkdownEditor>();
        Task publish = WriterButton(component, "Publish").ClickAsync(new());
        component.WaitForAssertion(() => Assert.Equal(1, editor.PublishCount));
        await component.InvokeAsync(() => field.Instance.NotifyEditorChanged("Later edit", field.Instance.DocumentKey));
        response.SetResult(new(true, new("posts/hello.md", "Published", "post-sha"), null));
        await publish.ConfigureAwait(true);
        component.WaitForAssertion(() => Assert.Single(component.FindAll(".markazor-local-save")), TimeSpan.FromSeconds(3));
        Assert.Equal("Later edit", component.Find(".markazor-editor-textarea").GetAttribute("value"));
        using JsonDocument json = JsonDocument.Parse(Assert.IsType<string>(storage.Invocations["saveDraft"][^1].Arguments[3]));
        Assert.True(json.RootElement.GetProperty("isNew").GetBoolean());
        Assert.Equal("Later edit", json.RootElement.GetProperty("body").GetString());
        Assert.DoesNotContain(storage.Invocations, invocation => invocation.Identifier == "removeDraft");
    }

    [Fact]
    public void WriterNeverWritesAnOpenDocumentToANewBranchAfterRefresh()
    {
        using BunitContext context = new();
        FakeSession session = new();
        IRenderedComponent<StudioWriterPanel> component = RenderWriter(context, new FakeEditor(), session: session);
        component.Find(".markazor-editor-textarea").Input("Belongs to main");
        session.SetupStatus = session.SetupStatus! with { Repository = new("owner", "repo", "staging") };
        WriterButton(component, "Refresh").Click();
        Assert.Contains("previous target", component.Markup, StringComparison.Ordinal);
        Assert.Equal("Belongs to main", component.Find(".markazor-editor-textarea").GetAttribute("value"));
        Assert.True(WriterButton(component, "Delete").HasAttribute("disabled"));
        Assert.True(WriterButton(component, "Save").HasAttribute("disabled"));
        Assert.True(WriterButton(component, "Publish").HasAttribute("disabled"));
    }

    [Fact]
    public void CatalogWarningAfterSaveKeepsTheSuccessfulWriteVisible()
    {
        using BunitContext context = new();
        FakeCatalog catalog = new();
        FakeEditor editor = new() { SaveSucceeds = true };
        IRenderedComponent<StudioWriterPanel> component = RenderWriter(context, editor, catalog);
        catalog.Warning = "The previous list was preserved.";
        component.Find(".markazor-editor-textarea").Input("My saved draft");
        WriterButton(component, "Save").Click();
        Assert.Contains("Saved to GitHub", component.Markup, StringComparison.Ordinal);
        Assert.Contains("The previous list was preserved.", component.Markup, StringComparison.Ordinal);
        Assert.Equal("My saved draft", component.Find(".markazor-editor-textarea").GetAttribute("value"));
        catalog.Warning = null;
        catalog.EnqueueRefresh([ContentEntry("drafts/hello.md", "New Searchable Title", true, "saved-sha")]);
        WriterButton(component, "Refresh").Click();
        component.Find(".markazor-content-search").Input("Searchable");
        Assert.Single(component.FindAll(".markazor-article-row"));
        Assert.Contains("New Searchable Title", component.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void CancelDeleteFlushesLatestInputAndKeepsMetadata()
    {
        using BunitContext context = new();
        context.JSInterop.SetupModule("./_content/Markazor/markazor-markdown-editor.js")
            .Setup<string>("getValue", _ => true).SetResult("Not yet synchronized");
        context.JSInterop.Setup<bool>("confirm", _ => true).SetResult(false);
        FakeEditor editor = new();
        IRenderedComponent<StudioWriterPanel> component = RenderWriter(context, editor);
        GetMetadataInput(component, "Title").Input("Local title");
        WriterButton(component, "Delete").Click();

        string prompt = Assert.IsType<string>(Assert.Single(context.JSInterop.Invocations["confirm"]).Arguments[0]);
        Assert.Contains("drafts/hello.md", prompt, StringComparison.Ordinal);
        Assert.Contains("Unsaved", prompt, StringComparison.Ordinal);
        Assert.Empty(editor.DeleteShas);
        Assert.Equal("Local title", GetMetadataInput(component, "Title").GetAttribute("value"));
        Assert.Equal("Not yet synchronized", component.Find(".markazor-editor-textarea").GetAttribute("value"));
    }

    [Fact]
    public async Task CancelDeleteKeepsPendingImageForSaving()
    {
        using BunitContext context = new();
        var module = context.JSInterop.SetupModule("./_content/Markazor/markazor-markdown-editor.js");
        context.JSInterop.Setup<bool>("confirm", _ => true).SetResult(false);
        FakeEditor editor = new() { SaveSucceeds = true };
        IRenderedComponent<StudioWriterPanel> component = RenderWriter(context, editor);
        IRenderedComponent<MarkazorMarkdownEditor> field = component.FindComponent<MarkazorMarkdownEditor>();
        await component.InvokeAsync(() => field.Instance.NotifyImageFile(
            "sample.png", "image/png", [1, 2, 3], field.Instance.DocumentKey));
        string inserted = Assert.IsType<string>(Assert.Single(module.Invocations["insertText"]).Arguments[1]);
        string path = inserted[(inserted.IndexOf("](", StringComparison.Ordinal) + 2)..^1];
        Assert.StartsWith("../drafts/assets/", path, StringComparison.Ordinal);
        module.Setup<string[]>("getImageUrls", _ => true).SetResult([path]);
        module.Setup<string>("getValue", _ => true).SetResult("Draft body\n" + inserted);

        await WriterButton(component, "Delete").ClickAsync(new());
        string prompt = Assert.IsType<string>(Assert.Single(context.JSInterop.Invocations["confirm"]).Arguments[0]);
        Assert.Contains("Pending images to discard: 1", prompt, StringComparison.Ordinal);
        Assert.Empty(editor.DeleteShas);

        await WriterButton(component, "Save").ClickAsync(new());
        Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<MarkazorEditorAsset>>(editor.LastSavedAssets));
    }

    [Fact]
    public void DeleteConflictRequiresLoadingTheComparedVersionAndConfirmingAgain()
    {
        using BunitContext context = new();
        context.JSInterop.Setup<bool>("confirm", _ => true).SetResult(true);
        FakeEditor editor = new()
        {
            NextDelete = new(false, "Changed", MarkazorGitHubClientResultKind.Conflict,
                new("drafts/hello.md", "", "Remote work", "next-sha")),
        };
        IRenderedComponent<StudioWriterPanel> component = RenderWriter(context, editor);
        WriterButton(component, "Delete").Click();

        Assert.Contains("Remote work", component.Find(".markazor-conflict").TextContent, StringComparison.Ordinal);
        Assert.True(WriterButton(component, "Delete").HasAttribute("disabled"));
        Assert.Equal("draft-sha", Assert.Single(editor.DeleteShas));
        WriterButton(component, "Use GitHub version").Click();
        WriterButton(component, "Delete").Click();

        Assert.Equal(["draft-sha", "next-sha"], editor.DeleteShas);
        Assert.Equal(2, context.JSInterop.Invocations["confirm"].Count);
        Assert.Empty(component.FindAll(".markazor-document-actions"));
    }

    [Fact]
    public void FailedDeleteOfPublishedArticlePreservesLocalWork()
    {
        using BunitContext context = new();
        context.JSInterop.Setup<bool>("confirm", _ => true).SetResult(true);
        FakeEditor editor = new() { DeleteException = new HttpRequestException("Network failure") };
        IRenderedComponent<StudioWriterPanel> component = RenderWriter(context, editor,
            new FakeCatalog([ContentEntry("posts/hello.md", "Hello", isDraft: false, sha: "draft-sha")]));
        component.Find(".markazor-editor-textarea").Input("Keep this text");
        WriterButton(component, "Delete").Click();

        string prompt = Assert.IsType<string>(Assert.Single(context.JSInterop.Invocations["confirm"]).Arguments[0]);
        Assert.Contains("published article posts/hello.md", prompt, StringComparison.Ordinal);
        Assert.Contains("did not confirm", component.Markup, StringComparison.Ordinal);
        Assert.Equal("Keep this text", component.Find(".markazor-editor-textarea").GetAttribute("value"));
        Assert.False(WriterButton(component, "Save").HasAttribute("disabled"));
    }

    [Fact]
    public void PublishConflictComparesBothVersionsAndOnlySavesAgainstTheReviewedSha()
    {
        using BunitContext context = new();
        context.JSInterop.Setup<bool>("confirm", _ => true).SetResult(false);
        FakeEditor editor = new()
        {
            PublishTask = Task.FromResult(new MarkazorEditorOperationResult<MarkazorEditorDocument>(
                false, null, "Changed", MarkazorGitHubClientResultKind.Conflict,
                new("drafts/hello.md", "Local work", "Remote work", "reviewed-sha"))),
        };
        IRenderedComponent<StudioWriterPanel> component = RenderWriter(context, editor);
        component.Find(".markazor-editor-textarea").Input("Local work");
        WriterButton(component, "Publish").Click();
        Assert.Contains("Local work", component.Find(".markazor-conflict").TextContent, StringComparison.Ordinal);
        Assert.Contains("Remote work", component.Find(".markazor-conflict").TextContent, StringComparison.Ordinal);
        WriterButton(component, "Use GitHub version").Click();
        Assert.Equal("Local work", component.Find(".markazor-editor-textarea").GetAttribute("value"));

        WriterButton(component, "Save editor over latest").Click();
        Assert.Equal("reviewed-sha", editor.LastSavedSha);
        Assert.Equal("drafts/hello.md", editor.LastSavedPath);
        Assert.Equal(1, editor.PublishCount);
        Assert.Contains("Remote edit", component.Find(".markazor-conflict").TextContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(MarkazorGitHubClientResultKind.NotFound)]
    [InlineData(MarkazorGitHubClientResultKind.Conflict)]
    public void MissingSourceOrOccupiedDestinationOffersNewDraftWithoutOverwriting(MarkazorGitHubClientResultKind kind)
    {
        using BunitContext context = new();
        FakeEditor editor = new()
        {
            PublishTask = Task.FromResult(new MarkazorEditorOperationResult<MarkazorEditorDocument>(false, null, "Unavailable", kind)),
            SaveSucceeds = true,
        };
        IRenderedComponent<StudioWriterPanel> component = RenderWriter(context, editor);
        component.Find(".markazor-editor-textarea").Input("Keep this text");
        WriterButton(component, "Publish").Click();
        Assert.Empty(component.FindAll(".markazor-conflict"));
        WriterButton(component, "Create draft copy").Click();
        Assert.Null(editor.LastSavedPath);
        WriterButton(component, "Save").Click();
        Assert.NotEqual("drafts/hello.md", editor.LastSavedPath);
        Assert.StartsWith("drafts/", editor.LastSavedPath, StringComparison.Ordinal);
        Assert.Null(editor.LastSavedSha);
        Assert.Contains("Keep this text", editor.LastSavedMarkdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EditorShowsSavingBeforeFlushingAndAllowsConflictRecovery()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var flush = context.JSInterop.SetupModule("./_content/Markazor/markazor-markdown-editor.js")
            .Setup<string>("getValue", _ => true);
        FakeSession session = new();
        FakeCatalog catalog = new();
        FakeEditor editor = new();
        context.Services.AddSingleton<IMarkazorClientSession>(session);
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: true, canPush: true)));
        context.Services.AddSingleton<IMarkazorSettingsSyncService>(new FakeSettingsSyncService());
        context.Services.AddSingleton<IMarkazorContentCatalog>(catalog);
        context.Services.AddSingleton<IMarkazorMarkdownImages, MarkazorMarkdownImages>();
        context.Services.AddSingleton<IMarkazorEditorService>(editor);

        IRenderedComponent<StudioWriterPanel> component = context.Render<StudioWriterPanel>();

        component.WaitForAssertion(() =>
            Assert.Contains("drafts/hello.md", component.Markup, StringComparison.Ordinal));
        await component.Find(".markazor-editor-textarea").InputAsync(new() { Value = "Local edit" });
        AngleSharp.Dom.IElement publish = component.FindAll("button")
            .Single(button => string.Equals(button.TextContent.Trim(), "Publish", StringComparison.Ordinal));
        Assert.False(publish.HasAttribute("disabled"));

        Task saving = component.FindAll("button")
            .Single(button => string.Equals(button.TextContent.Trim(), "Save", StringComparison.Ordinal))
            .ClickAsync(new());

        component.WaitForAssertion(() =>
        {
            Assert.Equal("Saving to GitHub...", component.Find(".markazor-document-state [role='status']").TextContent);
            Assert.True(component.FindAll("button").Single(button => button.TextContent.Trim() == "Saving...").HasAttribute("disabled"));
            Assert.Null(editor.LastSavedPath);
        });
        flush.SetResult("Local edit");
        await saving.ConfigureAwait(true);

        component.WaitForAssertion(() =>
        {
            Assert.Contains("GitHub changed this file", component.Markup, StringComparison.Ordinal);
            Assert.Contains("Use GitHub version", component.Markup, StringComparison.Ordinal);
            Assert.Contains("Save editor over latest", component.Markup, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void EditorSplitsMetadataFromBodyAndComposesDocumentOnSave()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        FakeSession session = new();
        FakeCatalog catalog = new();
        FakeEditor editor = new() { SaveSucceeds = true };
        context.Services.AddSingleton<IMarkazorClientSession>(session);
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: true, canPush: true)));
        context.Services.AddSingleton<IMarkazorSettingsSyncService>(new FakeSettingsSyncService());
        context.Services.AddSingleton<IMarkazorContentCatalog>(catalog);
        context.Services.AddSingleton<IMarkazorMarkdownImages, MarkazorMarkdownImages>();
        context.Services.AddSingleton<IMarkazorEditorService>(editor);

        IRenderedComponent<StudioWriterPanel> component = context.Render<StudioWriterPanel>();

        component.WaitForAssertion(() =>
        {
            Assert.Contains("drafts/hello.md", component.Markup, StringComparison.Ordinal);
            Assert.Equal("Draft body", component.Find(".markazor-editor-textarea").GetAttribute("value"));
            Assert.Equal("Hello", GetMetadataInput(component, "Title").GetAttribute("value"));
            Assert.DoesNotContain("---", component.Find(".markazor-editor-textarea").GetAttribute("value"), StringComparison.Ordinal);
            Assert.Contains("Insert image", component.Markup, StringComparison.Ordinal);
            Assert.Empty(component.FindAll(".markazor-asset-tools"));
        });

        GetMetadataInput(component, "Title").Input(" Hello ");
        Assert.Contains("Saved", component.Find(".markazor-document-state").TextContent, StringComparison.Ordinal);
        GetMetadataInput(component, "Title").Input("Edited title");
        Assert.Contains("Unsaved", component.Find(".markazor-document-state").TextContent, StringComparison.Ordinal);
        GetMetadataInput(component, "Tags").Input("one, \"reader, writer\", \"quoted \\\"tag\\\"\"");
        component.Find(".markazor-editor-textarea").Input("Edited body with four words");
        Assert.Contains("5 words", component.Find(".markazor-document-state").TextContent, StringComparison.Ordinal);
        component.FindAll("button")
            .Single(button => string.Equals(button.TextContent.Trim(), "Save", StringComparison.Ordinal))
            .Click();

        component.WaitForAssertion(() =>
        {
            Assert.Equal("drafts/hello.md", editor.LastSavedPath);
            Assert.Contains("title: \"Edited title\"", editor.LastSavedMarkdown, StringComparison.Ordinal);
            Assert.Contains("draft: true", editor.LastSavedMarkdown, StringComparison.Ordinal);
            Assert.Contains("Edited body", editor.LastSavedMarkdown, StringComparison.Ordinal);
            Assert.StartsWith("---", editor.LastSavedMarkdown, StringComparison.Ordinal);
            Assert.Equal(["one", "reader, writer", "quoted \"tag\""], MarkdownContent.ParseArticleMeta("drafts/hello.md", editor.LastSavedMarkdown!).Tags);
            Assert.Contains("Saved", component.Find(".markazor-document-state").TextContent, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void EditorCreatesDraftWithSuggestedMetadata()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        FakeSession session = new();
        FakeCatalog catalog = new([]);
        FakeEditor editor = new();
        context.Services.AddSingleton<IMarkazorClientSession>(session);
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: true, canPush: true)));
        context.Services.AddSingleton<IMarkazorSettingsSyncService>(new FakeSettingsSyncService());
        context.Services.AddSingleton<IMarkazorContentCatalog>(catalog);
        context.Services.AddSingleton<IMarkazorMarkdownImages, MarkazorMarkdownImages>();
        context.Services.AddSingleton<IMarkazorEditorService>(editor);

        IRenderedComponent<StudioWriterPanel> component = context.Render<StudioWriterPanel>();

        component.WaitForAssertion(() =>
            Assert.Contains("No documents yet. Create a draft to get started.", component.Markup, StringComparison.Ordinal));

        component.FindAll("button")
            .Single(button => string.Equals(button.TextContent.Trim(), "New Draft", StringComparison.Ordinal))
            .Click();

        component.WaitForAssertion(() =>
        {
            Assert.Contains("drafts/new-draft-", component.Markup, StringComparison.Ordinal);
            Assert.Equal("Start writing.", component.Find(".markazor-editor-textarea").GetAttribute("value"));
            Assert.Equal("New Draft", GetMetadataInput(component, "Title").GetAttribute("value"));
            Assert.StartsWith("new-draft-", GetMetadataInput(component, "Slug").GetAttribute("value"), StringComparison.Ordinal);
            Assert.Empty(component.FindAll("input[type='radio']"));
            Assert.Contains("Draft ready.", component.Markup, StringComparison.Ordinal);
        });

        GetMetadataInput(component, "Path").Input("posts/new.md");
        Assert.True(WriterButton(component, "Save").HasAttribute("disabled"));
        Assert.True(WriterButton(component, "Publish").HasAttribute("disabled"));
        Assert.Contains("directly under drafts/", component.Markup, StringComparison.Ordinal);
        GetMetadataInput(component, "Path").Input(string.Empty);
        GetMetadataInput(component, "Path").Input("drafts/valid.md");
        Assert.False(WriterButton(component, "Save").HasAttribute("disabled"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WriterUsesTheFolderForPublicationStateAndLetsDraftsKeepInvalidTags(bool draft)
    {
        using BunitContext context = new();
        FakeEditor editor = new() { SaveSucceeds = true };
        string path = draft ? "drafts/hello.md" : "posts/hello.md";
        IRenderedComponent<StudioWriterPanel> component = RenderWriter(context, editor,
            new FakeCatalog([ContentEntry(path, "Hello", draft, "draft-sha")]));

        Assert.Empty(component.FindAll(".markazor-metadata-toolbar input[type=checkbox]"));
        Assert.Contains(draft ? "stay off the site until you publish" : "become public on the next deployment",
            component.Find(".markazor-draft-note").TextContent, StringComparison.Ordinal);
        GetMetadataInput(component, "Tags").Input("CI/CD");
        Assert.Contains("CI/CD", component.Find(".markazor-editor-main .markazor-warning").TextContent, StringComparison.Ordinal);
        Assert.Equal(!draft, WriterButton(component, "Save").HasAttribute("disabled"));
        Assert.True(WriterButton(component, "Publish").HasAttribute("disabled"));
        if (!draft)
        {
            GetMetadataInput(component, "Tags").Input("CI, CD");
        }

        WriterButton(component, "Save").Click();
        Assert.Contains(draft ? "draft: true" : "draft: false", editor.LastSavedMarkdown, StringComparison.Ordinal);
    }

    [Fact]
    public void EditorSyncsGeneratedDraftSlugWithTitleUntilPathIsEdited()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        FakeSession session = new();
        FakeCatalog catalog = new([]);
        FakeEditor editor = new();
        context.Services.AddSingleton<IMarkazorClientSession>(session);
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: true, canPush: true)));
        context.Services.AddSingleton<IMarkazorSettingsSyncService>(new FakeSettingsSyncService());
        context.Services.AddSingleton<IMarkazorContentCatalog>(catalog);
        context.Services.AddSingleton<IMarkazorMarkdownImages, MarkazorMarkdownImages>();
        context.Services.AddSingleton<IMarkazorEditorService>(editor);

        IRenderedComponent<StudioWriterPanel> component = context.Render<StudioWriterPanel>();
        component.WaitForAssertion(() =>
            Assert.Contains("No documents yet. Create a draft to get started.", component.Markup, StringComparison.Ordinal));

        component.FindAll("button")
            .Single(button => string.Equals(button.TextContent.Trim(), "New Draft", StringComparison.Ordinal))
            .Click();
        component.WaitForAssertion(() =>
            Assert.StartsWith("new-draft-", GetMetadataInput(component, "Slug").GetAttribute("value"), StringComparison.Ordinal));
        string generatedSlug = GetMetadataInput(component, "Slug").GetAttribute("value") ?? string.Empty;
        string timestamp = generatedSlug["new-draft-".Length..];

        GetMetadataInput(component, "Title").Input("Better Draft");

        component.WaitForAssertion(() =>
        {
            Assert.Equal("better-draft-" + timestamp, GetMetadataInput(component, "Slug").GetAttribute("value"));
            Assert.Contains("drafts/better-draft-" + timestamp + ".md", component.Markup, StringComparison.Ordinal);
        });

        GetMetadataInput(component, "Path").Input("drafts/custom.md");
        GetMetadataInput(component, "Title").Input("Another Title");

        component.WaitForAssertion(() =>
        {
            Assert.Equal("another-title-" + timestamp, GetMetadataInput(component, "Slug").GetAttribute("value"));
            Assert.Contains("drafts/custom.md", component.Markup, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void EditorRemovesStaleEntryWhenGitHubLoadReturnsNotFound()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        FakeSession session = new();
        FakeCatalog catalog = new();
        FakeEditor editor = new()
        {
            LoadResult = new MarkazorEditorOperationResult<MarkazorEditorDocument>(
                false,
                null,
                "The file was not found on GitHub.",
                MarkazorGitHubClientResultKind.NotFound),
        };
        context.Services.AddSingleton<IMarkazorClientSession>(session);
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: true, canPush: true)));
        context.Services.AddSingleton<IMarkazorSettingsSyncService>(new FakeSettingsSyncService());
        context.Services.AddSingleton<IMarkazorContentCatalog>(catalog);
        context.Services.AddSingleton<IMarkazorMarkdownImages, MarkazorMarkdownImages>();
        context.Services.AddSingleton<IMarkazorEditorService>(editor);

        IRenderedComponent<StudioWriterPanel> component = context.Render<StudioWriterPanel>();

        component.WaitForAssertion(() =>
        {
            Assert.Contains("This file no longer exists on GitHub.", component.Markup, StringComparison.Ordinal);
            Assert.DoesNotContain("drafts/hello.md", component.Markup, StringComparison.Ordinal);
            Assert.Empty(catalog.Entries);
            Assert.True(catalog.RefreshCount >= 2);
        });
    }

    [Fact]
    public async Task EditorShowsLoadingAndPreventsDuplicatePublishWhileGitHubResponds()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        FakeSession session = new();
        TaskCompletionSource catalogReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeCatalog catalog = new([]) { RefreshDelay = catalogReady.Task };
        catalog.EnqueueRefresh(
            [ContentEntry("drafts/hello.md", "Hello", isDraft: true, sha: "draft-sha")]);
        catalog.EnqueueRefresh(
            [ContentEntry("posts/hello.md", "Hello", isDraft: false, sha: "post-sha")]);
        TaskCompletionSource<MarkazorEditorOperationResult<MarkazorEditorDocument>> published = new(TaskCreationOptions.RunContinuationsAsynchronously);
        context.Services.AddSingleton<IMarkazorDeploymentService>(new FakeDeployments());
        FakeEditor editor = new() { PublishTask = published.Task };
        context.Services.AddSingleton<IMarkazorClientSession>(session);
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: true, canPush: true)));
        context.Services.AddSingleton<IMarkazorSettingsSyncService>(new FakeSettingsSyncService());
        context.Services.AddSingleton<IMarkazorContentCatalog>(catalog);
        context.Services.AddSingleton<IMarkazorMarkdownImages, MarkazorMarkdownImages>();
        context.Services.AddSingleton<IMarkazorEditorService>(editor);

        IRenderedComponent<StudioWriterPanel> component = context.Render<StudioWriterPanel>();

        component.WaitForAssertion(() =>
        {
            Assert.Equal("true", component.Find(".markazor-article-list").GetAttribute("aria-busy"));
            Assert.Contains("Loading articles from GitHub...", component.Find(".markazor-article-list").TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain("No documents yet.", component.Markup, StringComparison.Ordinal);
        });
        catalogReady.SetResult();
        component.WaitForAssertion(() =>
            Assert.Contains("drafts/hello.md", component.Markup, StringComparison.Ordinal));

        AngleSharp.Dom.IElement publishButton = component.Find(".markazor-document-actions .markazor-action-primary");
        Task publishing = publishButton.ClickAsync(new());
        component.WaitForAssertion(() =>
        {
            Assert.Equal("Publishing...", publishButton.TextContent);
            Assert.True(publishButton.HasAttribute("disabled"));
            Assert.Equal("Publishing to GitHub...", component.Find(".markazor-document-state [role='status']").TextContent);
        });

        Task duplicateClick = publishButton.ClickAsync(new());
        published.SetResult(new(
            true,
            new MarkazorEditorDocument(
                "posts/hello.md",
                """
                ---
                title: Hello
                draft: false
                ---

                Draft body
                """,
                "post-sha"),
            null, CommitSha: "publish-commit"));
        await Task.WhenAll(publishing, duplicateClick);

        component.WaitForAssertion(() =>
        {
            Assert.Equal(1, editor.PublishCount);
            Assert.Contains("Deployment status unknown", component.Markup, StringComparison.Ordinal);
            Assert.Contains("https://github.com/owner/repo/commit/publish-commit", component.Markup, StringComparison.Ordinal);
            Assert.Contains("posts/hello.md", component.Markup, StringComparison.Ordinal);
            Assert.DoesNotContain("drafts/hello.md", component.Markup, StringComparison.Ordinal);
            Assert.Equal("drafts/hello.md", editor.LastPublishedDraftPath);
            Assert.Equal("draft-sha", editor.LastPublishedDraftSha);
            Assert.Contains("Draft body", editor.LastPublishedMarkdown, StringComparison.Ordinal);
            Assert.Equal(2, catalog.RefreshCount);
            Assert.Equal(["posts/hello.md"], catalog.Entries.Select(static entry => entry.RelativePath));
        });
    }

    [Fact]
    public void EditorFiltersAndSearchesContentSidebarEntries()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        FakeSession session = new();
        FakeCatalog catalog = new(
        [
            ContentEntry("drafts/alpha.md", "Alpha Draft", isDraft: true, sha: "d1"),
            ContentEntry("posts/beta.md", "Beta Post", isDraft: false, sha: "p1"),
        ]);
        FakeEditor editor = new();
        context.Services.AddSingleton<IMarkazorClientSession>(session);
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: true, canPush: true)));
        context.Services.AddSingleton<IMarkazorSettingsSyncService>(new FakeSettingsSyncService());
        context.Services.AddSingleton<IMarkazorContentCatalog>(catalog);
        context.Services.AddSingleton<IMarkazorMarkdownImages, MarkazorMarkdownImages>();
        context.Services.AddSingleton<IMarkazorEditorService>(editor);

        IRenderedComponent<StudioWriterPanel> component = context.Render<StudioWriterPanel>();

        component.WaitForAssertion(() =>
            Assert.Equal(2, component.FindAll(".markazor-article-row").Count));

        component.FindAll(".markazor-sidebar-metrics button")
            .Single(button => button.TextContent.Contains("drafts", StringComparison.Ordinal))
            .Click();
        Assert.Single(component.FindAll(".markazor-article-row"));
        Assert.Contains("Alpha Draft", component.Find(".markazor-article-list").TextContent, StringComparison.Ordinal);

        component.FindAll(".markazor-sidebar-metrics button")
            .Single(button => button.TextContent.Contains("public", StringComparison.Ordinal))
            .Click();
        Assert.Single(component.FindAll(".markazor-article-row"));
        Assert.Contains("Beta Post", component.Find(".markazor-article-list").TextContent, StringComparison.Ordinal);

        component.FindAll(".markazor-sidebar-metrics button")
            .Single(button => button.TextContent.Contains("files", StringComparison.Ordinal))
            .Click();
        component.Find(".markazor-content-search").Input("nomatch");
        Assert.Empty(component.FindAll(".markazor-article-row"));
        Assert.Contains("No matching articles.", component.Find(".markazor-article-list").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void EditorBatchPublishesOnlyVisibleSelectedDrafts()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        FakeSession session = new();
        MarkazorContentEntry alphaDraft = ContentEntry("drafts/alpha.md", "Alpha Draft", isDraft: true, sha: "d1");
        MarkazorContentEntry betaDraft = ContentEntry("drafts/beta.md", "Beta Draft", isDraft: true, sha: "d2");
        MarkazorContentEntry existingPost = ContentEntry("posts/first.md", "First Post", isDraft: false, sha: "p1");
        FakeCatalog catalog = new([alphaDraft, betaDraft, existingPost]);
        context.Services.AddSingleton<IMarkazorDeploymentService>(new FakeDeployments());
        FakeEditor editor = new()
        {
            BatchPublishResult = new(
                true,
                [new MarkazorEditorDocument("posts/beta.md", "# Beta", "p2")],
                "batch-sha",
                null),
        };
        context.Services.AddSingleton<IMarkazorClientSession>(session);
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: true, canPush: true)));
        context.Services.AddSingleton<IMarkazorSettingsSyncService>(new FakeSettingsSyncService());
        context.Services.AddSingleton<IMarkazorContentCatalog>(catalog);
        context.Services.AddSingleton<IMarkazorMarkdownImages, MarkazorMarkdownImages>();
        context.Services.AddSingleton<IMarkazorEditorService>(editor);

        IRenderedComponent<StudioWriterPanel> component = context.Render<StudioWriterPanel>();
        component.WaitForAssertion(() => Assert.Contains(
            "drafts/alpha.md", component.Find(".markazor-document-title").TextContent, StringComparison.Ordinal));

        component.Find("input[aria-label='Select Alpha Draft']").Change(true);
        component.Find("input[aria-label='Select Beta Draft']").Change(true);
        component.Find(".markazor-editor-textarea").Input("Unsaved alpha");
        Assert.True(component.Find(".markazor-publish-selected").HasAttribute("disabled"));

        component.FindAll(".markazor-sidebar-metrics button")
            .Single(button => button.TextContent.Contains("public", StringComparison.Ordinal))
            .Click();
        Assert.Empty(component.FindAll(".markazor-publish-selected"));

        component.FindAll(".markazor-sidebar-metrics button")
            .Single(button => button.TextContent.Contains("drafts", StringComparison.Ordinal))
            .Click();
        component.Find(".markazor-content-search").Input("beta");
        Assert.Equal("Publish selected (1)", component.Find(".markazor-publish-selected").TextContent.Trim());

        catalog.EnqueueRefresh([alphaDraft, existingPost, ContentEntry("posts/beta.md", "Beta", isDraft: false, sha: "p2")]);
        component.Find(".markazor-publish-selected").Click();

        Assert.Contains("https://github.com/owner/repo/commit/batch-sha", component.Markup, StringComparison.Ordinal);
        MarkazorDraftSelection published = Assert.Single(editor.LastBatchPublishedDrafts);
        Assert.Equal("drafts/beta.md", published.Path);
        Assert.Equal("d2", published.Sha);
        Assert.Equal(session.SetupStatus!.Repository, published.Repository);
        component.Find(".markazor-content-search").Input(string.Empty);
        Assert.True(component.Find("input[aria-label='Select Alpha Draft']").HasAttribute("checked"));
        Assert.Equal("Unsaved alpha", component.Find(".markazor-editor-textarea").GetAttribute("value"));

        catalog.EnqueueRefresh([alphaDraft with { Sha = "edited-in-another-tab" }, existingPost]);
        component.FindAll("button").Single(button => button.TextContent.Trim() == "Refresh").Click();

        component.WaitForAssertion(() => Assert.Empty(component.FindAll(".markazor-publish-selected")));
        Assert.Contains("Selection cleared", component.Markup, StringComparison.Ordinal);
        Assert.False(component.Find("input[aria-label='Select Alpha Draft']").HasAttribute("checked"));
        Assert.Equal("Unsaved alpha", component.Find(".markazor-editor-textarea").GetAttribute("value"));
    }

    [Fact]
    public void SetupProgressStepperTracksCurrentAndCompletedSteps()
    {
        using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        FakeSession session = CreateUnconfiguredSession();
        session.SetupStatus = session.SetupStatus! with
        {
            MissingSettings = ["GITHUB_APP_CLIENT_SECRET", "repository.owner", "repository.name"],
        };
        context.Services.AddSingleton<IMarkazorClientSession>(session);
        context.Services.AddSingleton<IMarkazorSetupDiagnosticsService>(
            new FakeDiagnosticsService(CreateDiagnostics(ready: false, canPush: false)));

        IRenderedComponent<SetupPage> component = context.Render<SetupPage>();

        component.WaitForAssertion(() =>
        {
            IReadOnlyList<AngleSharp.Dom.IElement> steps = component.FindAll(".markazor-setup-progress li");
            Assert.Equal(4, steps.Count);
            Assert.Contains("is-current", steps[0].GetAttribute("class"), StringComparison.Ordinal);
            Assert.Contains("is-pending", steps[1].GetAttribute("class"), StringComparison.Ordinal);
        });

        SetInput(component, "GitHub App Client ID", "client-123");
        IReadOnlyList<AngleSharp.Dom.IElement> updatedSteps = component.FindAll(".markazor-setup-progress li");
        Assert.Contains("is-complete", updatedSteps[0].GetAttribute("class"), StringComparison.Ordinal);
        Assert.Contains("is-current", updatedSteps[1].GetAttribute("class"), StringComparison.Ordinal);
    }

    private static MarkazorRepositoryDiagnostics CreateDiagnostics(bool ready, bool canPush)
    {
        return new MarkazorRepositoryDiagnostics(
            Ready: ready,
            RepositoryAccessible: true,
            CanPull: true,
            CanPush: canPush,
            BranchAccessible: true,
            TreeReadable: true,
            GitHubDefaultBranch: "main",
            Errors: canPush ? [] : ["The GitHub authorization cannot push repository content."],
            Warnings: []);
    }

    private static void SetInput<TComponent>(
        IRenderedComponent<TComponent> component,
        string labelText,
        string value)
        where TComponent : Microsoft.AspNetCore.Components.IComponent
    {
        GetInput(component, labelText).Input(value);
    }

    private static AngleSharp.Dom.IElement GetInput<TComponent>(
        IRenderedComponent<TComponent> component,
        string labelText)
        where TComponent : Microsoft.AspNetCore.Components.IComponent
    {
        AngleSharp.Dom.IElement? input = component.FindAll("label")
            .Single(label => label.TextContent.Contains(labelText, StringComparison.Ordinal))
            .QuerySelector("input");

        return Assert.IsAssignableFrom<AngleSharp.Dom.IElement>(input);
    }

    private static void SetTextarea<TComponent>(
        IRenderedComponent<TComponent> component,
        string labelText,
        string value)
        where TComponent : Microsoft.AspNetCore.Components.IComponent
    {
        component.FindAll("label")
            .Single(label => label.TextContent.Contains(labelText, StringComparison.Ordinal))
            .QuerySelector("textarea")
            ?.Input(value);
    }

    private static AngleSharp.Dom.IElement GetMetadataInput(
        IRenderedComponent<StudioWriterPanel> component,
        string labelText)
    {
        AngleSharp.Dom.IElement? input = component.Find(".markazor-metadata-toolbar")
            .QuerySelectorAll("label")
            .Single(label => label.TextContent.Contains(labelText, StringComparison.Ordinal))
            .QuerySelector("input");

        return Assert.IsAssignableFrom<AngleSharp.Dom.IElement>(input);
    }

    private static ArticleMeta ReaderArticle(
        string slug,
        string title,
        string? category,
        IReadOnlyList<string> tags)
    {
        return new ArticleMeta(
            slug,
            title,
            "Summary",
            new DateTimeOffset(2026, 6, 6, 0, 0, 0, TimeSpan.Zero),
            tags,
            category,
            $"posts/{slug}.md",
            "/posts/" + slug,
            IsDraft: false);
    }

    private static MarkazorContentEntry ContentEntry(
        string path,
        string title,
        bool isDraft,
        string? sha,
        bool existsOnGitHub = true)
    {
        string slug = Path.GetFileNameWithoutExtension(path);

        return new MarkazorContentEntry(
            new ArticleMeta(
                slug,
                title,
                string.Empty,
                DateTimeOffset.UnixEpoch,
                [],
                null,
                path,
                "/posts/" + slug,
                isDraft),
            sha,
            existsOnGitHub);
    }

    private sealed class FakeDiagnosticsService(
        MarkazorRepositoryDiagnostics diagnostics) : IMarkazorSetupDiagnosticsService
    {
        public int RunCount { get; private set; }

        public Task<MarkazorRepositoryDiagnostics> RunAsync(
            CancellationToken cancellationToken = default)
        {
            RunCount++;
            return Task.FromResult(diagnostics);
        }
    }

    private sealed class FakeSettingsSyncService : IMarkazorSettingsSyncService
    {
        public MarkazorSiteSettings? LastSettings { get; private set; }

        public MarkazorSettingsAsset? LastSiteIcon { get; private set; }

        public MarkazorSettingsSyncResult? Loaded { get; init; }

        public MarkazorSettingsSyncResult? NextSave { get; set; }

        public MarkazorSettingsVersion? LastVersion { get; private set; }

        public Task<MarkazorSettingsSyncResult> LoadAsync(MarkazorRepositoryStatus target, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Loaded ?? new MarkazorSettingsSyncResult(true, null, null, Version: new(target, null, null)));
        }

        public Task<MarkazorSettingsSyncResult> SaveAsync(
            MarkazorSiteSettings settings,
            MarkazorSettingsVersion? expected,
            MarkazorSettingsAsset? siteIcon = null,
            CancellationToken cancellationToken = default)
        {
            LastSettings = settings;
            LastSiteIcon = siteIcon;
            LastVersion = expected;
            MarkazorSettingsSyncResult result = NextSave ?? new(true, "commit-sha", null,
                Version: new(new(settings.Repository.Owner, settings.Repository.Name, settings.Repository.DefaultBranch), "saved", null));
            NextSave = null;
            return Task.FromResult(result);
        }
    }

    private sealed class FakeSession(
        bool isAuthenticated = true,
        Exception? loadSetupException = null,
        IReadOnlyList<string>? missingSettings = null,
        bool restoreSession = false) : IMarkazorClientSession
    {
        private bool authenticated = isAuthenticated;

        public long? GitHubAccountId { get; set; }

        public int GetAccessTokenCount { get; private set; }

        public MarkazorGitHubAuthorizationRequest? LastAuthorizationRequest { get; private set; }

        public MarkazorSetupStatus? SetupStatus { get; set; } = new(
            Ready: true,
            MissingSettings: missingSettings ?? [],
            Site: new MarkazorSitePublicSettings
            {
                Name = "Component Test Site",
                Description = "Component test description.",
                BaseUrls = [new Uri("http://localhost/")],
            },
            GitHub: new MarkazorGitHubSettings { ClientId = "client-id" },
            Repository: new MarkazorRepositoryStatus("owner", "repo", "main"),
            Theme: new MarkazorThemeSettings { Name = "default" },
            ExpectedStaticWebAppsBuildSettings: new MarkazorStaticWebAppsBuildSettings(
                "src/App",
                "src/Api",
                "wwwroot"));

        public string? AccessToken => authenticated ? "token" : null;

        public DateTimeOffset? AccessTokenExpiresAtUtc => authenticated
            ? DateTimeOffset.UtcNow.AddHours(1)
            : null;

        public bool IsReady => true;

        public bool IsAuthenticated => authenticated;

        public Task<MarkazorSetupStatus?> LoadSetupStatusAsync(CancellationToken cancellationToken = default)
        {
            if (loadSetupException is not null)
            {
                return Task.FromException<MarkazorSetupStatus?>(loadSetupException);
            }

            return Task.FromResult(SetupStatus);
        }

        public Task<MarkazorGitHubAuthorizationResponse> StartGitHubAuthorizationAsync(
            MarkazorGitHubAuthorizationRequest? request = null,
            CancellationToken cancellationToken = default)
        {
            LastAuthorizationRequest = request;
            return Task.FromResult(new MarkazorGitHubAuthorizationResponse(
                new Uri("https://github.test/authorize"),
                DateTimeOffset.UtcNow.AddMinutes(10)));
        }

        public Task<bool> CompleteGitHubAuthorizationAsync(
            MarkazorGitHubCallbackRequest request,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(true);
        }

        public Task<bool> RefreshAccessTokenAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(true);
        }

        public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default)
        {
            GetAccessTokenCount++;
            authenticated |= restoreSession;
            return Task.FromResult(AccessToken);
        }

        public Task<MarkazorGitHubClientResult<T>> ExecuteGitHubAsync<T>(
            Func<MarkazorGitHubRepositoryClient, string, CancellationToken, Task<MarkazorGitHubClientResult<T>>> operation,
            MarkazorRepositorySettings? repository = null, CancellationToken cancellationToken = default)
        {
            if (typeof(T) == typeof(GitHubUserResponse))
            {
                return Task.FromResult(GitHubAccountId is { } account
                    ? new MarkazorGitHubClientResult<T>(MarkazorGitHubClientResultKind.Success,
                        (T)(object)new GitHubUserResponse(account), System.Net.HttpStatusCode.OK, null)
                    : new MarkazorGitHubClientResult<T>(MarkazorGitHubClientResultKind.Forbidden,
                        default, System.Net.HttpStatusCode.Forbidden, "No user"));
            }

            throw new NotSupportedException();
        }
    }

    private static FakeSession CreateUnconfiguredSession(bool restoreSession = false)
    {
        FakeSession session = new(isAuthenticated: false, restoreSession: restoreSession);
        session.SetupStatus = session.SetupStatus! with
        {
            Ready = false,
            MissingSettings = ["github.clientId", "repository.owner", "repository.name"],
            GitHub = new MarkazorGitHubSettings { ClientId = string.Empty },
            Repository = new MarkazorRepositoryStatus(string.Empty, string.Empty, "main"),
        };
        return session;
    }

    private sealed class FakeCatalog : IMarkazorContentCatalog
    {
        private readonly Queue<IReadOnlyList<MarkazorContentEntry>> refreshEntries = [];
        private List<MarkazorContentEntry> entries;

        public FakeCatalog()
            : this([ContentEntry("drafts/hello.md", "Hello", isDraft: true, sha: "draft-sha")])
        {
        }

        public FakeCatalog(IReadOnlyList<MarkazorContentEntry> entries)
        {
            this.entries = [.. entries];
        }

        public IReadOnlyList<MarkazorContentEntry> Entries => entries;

        public bool IsBuildIndexFallback => false;

        public string? Warning { get; set; }

        public int RefreshCount { get; private set; }

        public Task RefreshDelay { get; init; } = Task.CompletedTask;

        public void EnqueueRefresh(IReadOnlyList<MarkazorContentEntry> nextEntries)
        {
            refreshEntries.Enqueue(nextEntries);
        }

        public async Task<IReadOnlyList<MarkazorContentEntry>> RefreshAsync(
            CancellationToken cancellationToken = default)
        {
            RefreshCount++;
            await RefreshDelay.ConfigureAwait(false);
            if (refreshEntries.TryDequeue(out IReadOnlyList<MarkazorContentEntry>? nextEntries))
            {
                entries = [.. nextEntries];
            }

            return Entries;
        }

        public void UpsertDocument(string path, string markdown, string? sha)
        {
            entries.RemoveAll(entry => string.Equals(entry.RelativePath, path, StringComparison.Ordinal));
            entries.Add(new MarkazorContentEntry(
                MarkdownContent.ParseArticleMeta(path, markdown),
                sha,
                ExistsOnGitHub: !string.IsNullOrWhiteSpace(sha)));
        }

        public void Remove(string path)
        {
            entries.RemoveAll(entry => string.Equals(entry.RelativePath, path, StringComparison.Ordinal));
        }
    }

    private sealed class FakeEditor : IMarkazorEditorService
    {
        public MarkazorEditorOperationResult<MarkazorEditorDocument>? LoadResult { get; init; }

        public Task<MarkazorEditorOperationResult<MarkazorEditorDocument>>? PublishTask { get; init; }

        public MarkazorBatchPublishResult? BatchPublishResult { get; init; }

        public bool SaveSucceeds { get; init; }

        public string? WriteCommit { get; init; }

        public string? LastSavedPath { get; private set; }

        public string? LastSavedMarkdown { get; private set; }

        public string? LastSavedSha { get; private set; }

        public IReadOnlyList<MarkazorEditorAsset>? LastSavedAssets { get; private set; }

        public string? LastPublishedDraftPath { get; private set; }

        public string? LastPublishedMarkdown { get; private set; }

        public string? LastPublishedDraftSha { get; private set; }

        public IReadOnlyList<MarkazorEditorAsset>? LastPublishedAssets { get; private set; }
        public int PublishCount { get; private set; }

        public IReadOnlyList<MarkazorDraftSelection> LastBatchPublishedDrafts { get; private set; } = [];

        public Task<MarkazorEditorOperationResult<MarkazorEditorDocument>> LoadAsync(
            string path,
            CancellationToken cancellationToken = default)
        {
            if (LoadResult is not null)
            {
                return Task.FromResult(LoadResult);
            }

            return Task.FromResult(new MarkazorEditorOperationResult<MarkazorEditorDocument>(
                true,
                new MarkazorEditorDocument(
                    path,
                    """
                    ---
                    title: Hello
                    draft: true
                    ---

                    Draft body
                    """,
                    "draft-sha"),
                null));
        }

        public Task<MarkazorEditorOperationResult<MarkazorEditorDocument>> SaveAsync(
            string path,
            string markdown,
            string? sha,
            IReadOnlyList<MarkazorEditorAsset>? assets = null,
            CancellationToken cancellationToken = default)
        {
            LastSavedPath = path;
            LastSavedMarkdown = markdown;
            LastSavedSha = sha;
            LastSavedAssets = assets;

            if (SaveSucceeds)
            {
                return Task.FromResult(new MarkazorEditorOperationResult<MarkazorEditorDocument>(
                    true,
                    new MarkazorEditorDocument(path, markdown, "saved-sha"),
                    null, CommitSha: WriteCommit));
            }

            return Task.FromResult(new MarkazorEditorOperationResult<MarkazorEditorDocument>(
                false,
                null,
                "The file changed on GitHub.",
                MarkazorGitHubClientResultKind.Conflict,
                new MarkazorEditorConflict(path, markdown, "Remote edit", "remote-sha")));
        }

        public List<string?> DeleteShas { get; } = [];

        public MarkazorEditorOperationResult? NextDelete { get; set; }

        public HttpRequestException? DeleteException { get; init; }

        public Task<MarkazorEditorOperationResult> DeleteAsync(
            string path,
            string? sha,
            CancellationToken cancellationToken = default)
        {
            DeleteShas.Add(sha);
            if (DeleteException is not null)
            {
                return Task.FromException<MarkazorEditorOperationResult>(DeleteException);
            }

            MarkazorEditorOperationResult result = NextDelete ?? new(true, null);
            NextDelete = null;
            return Task.FromResult(result);
        }

        public Task<MarkazorEditorOperationResult<MarkazorEditorDocument>> PublishDraftAsync(
            string draftPath,
            string markdown,
            string? draftSha,
            IReadOnlyList<MarkazorEditorAsset>? assets = null,
            CancellationToken cancellationToken = default)
        {
            PublishCount++;
            LastPublishedDraftPath = draftPath;
            LastPublishedMarkdown = markdown;
            LastPublishedDraftSha = draftSha;
            LastPublishedAssets = assets;

            return PublishTask ?? Task.FromResult(new MarkazorEditorOperationResult<MarkazorEditorDocument>(
                false,
                null,
                "Publish is not configured."));
        }

        public Task<MarkazorBatchPublishResult> PublishDraftsAsync(
            IReadOnlyList<MarkazorDraftSelection> drafts,
            CancellationToken cancellationToken = default)
        {
            LastBatchPublishedDrafts = drafts;
            return Task.FromResult(BatchPublishResult ?? throw new NotSupportedException());
        }
    }

    private sealed class FakePwaUpdateService : IMarkazorPwaUpdateService
    {
        private TaskCompletionSource? activationCompletion;

        public bool Activated { get; private set; }

        public Task<bool> WaitForUpdateAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(true);
        }

        public Task ActivateUpdateAsync(CancellationToken cancellationToken = default)
        {
            Activated = true;
            return activationCompletion?.Task ?? Task.CompletedTask;
        }

        public void HoldActivation()
        {
            activationCompletion = new TaskCompletionSource();
        }

        public void CompleteActivation()
        {
            activationCompletion?.SetResult();
        }
    }
}
