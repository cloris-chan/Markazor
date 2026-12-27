using System.Net;
using System.Text;
using System.Text.Json;
using Markazor.Client;
using Markazor.Core.Setup;

namespace Markazor.Tests;

public sealed class MarkazorDeploymentServiceTests
{
    private const string Sha = "0123456789012345678901234567890123456789";
    private const string Workflow = ".github/workflows/azure-static-web-apps-example.yml";
    private static readonly Uri ProductionSite = new("https://site.example/");
    private static readonly MarkazorRepositoryStatus Target = new("owner", "blog", "release/main");
    private static readonly MarkazorSiteCommit Commit = new(Target, Sha, true, ProductionSite);

    [Theory]
    [InlineData("queued", null, MarkazorDeploymentState.Pending)]
    [InlineData("in_progress", null, MarkazorDeploymentState.Pending)]
    [InlineData("completed", "failure", MarkazorDeploymentState.Failed)]
    [InlineData("completed", "cancelled", MarkazorDeploymentState.Failed)]
    [InlineData("completed", "success", MarkazorDeploymentState.Unknown)]
    [InlineData("completed", "skipped", MarkazorDeploymentState.Unknown)]
    public async Task FollowsTheMatchingAzurePushButNeverTreatsWorkflowSuccessAsDeployment(
        string status, string? conclusion, MarkazorDeploymentState expected)
    {
        using Handler handler = new() { Runs = [Run(status, conclusion)] };

        Assert.Equal(expected, await CheckAsync(handler, Commit));
        Assert.Equal($"https://api.github.com/repos/owner/blog/actions/runs?event=push&branch=release%2Fmain&head_sha={Sha}&per_page=100",
            handler.WorkflowRequest?.AbsoluteUri);
        Assert.True(handler.NoCache);
    }

    [Fact]
    public async Task OnlyMatchingProductionResponseProvesTheCommitIsLive()
    {
        using Handler handler = new() { PublishedRevision = Commit.RevisionId };
        Assert.Equal(MarkazorDeploymentState.Live, await CheckAsync(handler, Commit));
        Assert.Null(handler.WorkflowRequest);
        Assert.True(handler.NoCache);

        Assert.Equal(MarkazorDeploymentState.Unknown, await CheckAsync(handler, Commit with { Repository = Target with { Owner = "fork" } }));
        Assert.Equal(MarkazorDeploymentState.Unknown, await CheckAsync(handler, Commit with { Repository = Target with { DefaultBranch = "dev" } }));
        Assert.Equal(MarkazorDeploymentState.Unknown, await CheckAsync(handler, Commit with { Sha = new string('a', 40) }));
        Assert.Equal(MarkazorDeploymentState.Unknown, await CheckAsync(handler, Commit with { ProductionSite = new Uri("https://other.example") }));
    }

    [Fact]
    public async Task PreviewAndUnrelatedChecksAreIgnored()
    {
        using Handler handler = new()
        {
            Runs =
            [
                Run("in_progress", null, branch: "preview"),
                Run("in_progress", null, name: "other/blog"),
                Run("in_progress", null, sha: "unrelated"),
                Run("completed", "failure", path: ".github/workflows/verify.yml"),
                Run("completed", "failure", trigger: "pull_request"),
            ],
        };
        Assert.Equal(MarkazorDeploymentState.Unknown, await CheckAsync(handler, Commit));
    }

    [Fact]
    public async Task NewestRunWinsRegardlessOfResponseOrderAndMultipleDeploymentTargetsAreAmbiguous()
    {
        using Handler handler = new()
        {
            Runs = [Run("completed", "failure", id: 20), Run("in_progress", null, id: 15)],
        };
        Assert.Equal(MarkazorDeploymentState.Failed, await CheckAsync(handler, Commit));
        handler.Runs = [Run("completed", "failure", id: 15), Run("in_progress", null, id: 20)];
        Assert.Equal(MarkazorDeploymentState.Pending, await CheckAsync(handler, Commit));
        handler.Runs = [Run("completed", "failure"), Run("in_progress", null, path: ".github/workflows/azure-static-web-apps-staging.yml")];
        Assert.Equal(MarkazorDeploymentState.Unknown, await CheckAsync(handler, Commit));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task MissingPermissionsAndUnavailableSitesAreUnknown(HttpStatusCode status)
    {
        using Handler handler = new() { Status = status, Offline = true };
        Assert.Equal(MarkazorDeploymentState.Unknown, await CheckAsync(handler, Commit));
        Assert.NotNull(handler.WorkflowRequest);
    }

    [Fact]
    public async Task DraftOnlyAndMissingCommitAreNotDeploymentTargets()
    {
        using Handler handler = new();
        Assert.Equal(MarkazorDeploymentState.Unknown, await CheckAsync(handler, Commit with { ChangesSite = false }));
        Assert.Equal(MarkazorDeploymentState.Unknown, await CheckAsync(handler, Commit with { Sha = "not-a-commit" }));
        Assert.Null(handler.WorkflowRequest);
        Assert.False(handler.NoCache);
        Assert.Null(MarkazorSiteCommit.FromWrite(Target, null, true, ProductionSite));
    }

    private static object Run(string status, string? conclusion, string sha = Sha, string branch = "release/main",
        string name = "owner/blog", string path = Workflow, string trigger = "push", long id = 1) =>
        new { id, head_sha = sha, head_branch = branch, repository = new { full_name = name }, path, @event = trigger, status, conclusion };

    private static async Task<MarkazorDeploymentState> CheckAsync(Handler handler, MarkazorSiteCommit commit)
    {
        using HttpClient http = new(handler, disposeHandler: false) { BaseAddress = ProductionSite };
        using MarkazorClientSession session = new(http);
        MarkazorDeploymentService deployments = new(http, session);
        return await deployments.CheckAsync(commit, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private sealed class Handler : HttpMessageHandler
    {
        public string PublishedRevision { get; init; } = "unknown";

        public bool Offline { get; init; }

        public bool NoCache { get; private set; }

        public IReadOnlyList<object> Runs { get; set; } = [];

        public Uri? WorkflowRequest { get; private set; }

        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri url = request.RequestUri!;
            if (url.AbsolutePath == "/api/auth/github/refresh")
            {
                return Respond("""{"accessToken":"stub","accessTokenExpiresAtUtc":"2099-06-01T00:00:00Z"}""");
            }

            if (url.AbsolutePath == "/_markazor/revision.txt")
            {
                NoCache = request.Headers.CacheControl is { NoCache: true, NoStore: true } && url.Query.StartsWith("?check=", StringComparison.Ordinal);
                Assert.Null(request.Headers.Authorization);
                if (Offline)
                {
                    throw new HttpRequestException("Offline");
                }

                return Respond(PublishedRevision);
            }

            WorkflowRequest = url;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("stub", request.Headers.Authorization?.Parameter);
            return Respond(JsonSerializer.Serialize(new { workflow_runs = Runs }), Status);

            Task<HttpResponseMessage> Respond(string body, HttpStatusCode code = HttpStatusCode.OK) =>
                Task.FromResult(new HttpResponseMessage(code)
                {
                    RequestMessage = request,
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                });
        }
    }
}
