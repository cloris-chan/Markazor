using System.Net.Http.Headers;
using System.Text.Json;
using Markazor.Core.GitHub;
using Markazor.Core.Setup;

namespace Markazor.Client;

public enum MarkazorDeploymentState
{
    Unknown,
    Pending,
    Live,
    Failed,
}

public interface IMarkazorDeploymentService
{
    Task<MarkazorDeploymentState> CheckAsync(MarkazorSiteCommit commit, CancellationToken cancellationToken = default);
}

public sealed class MarkazorDeploymentService(HttpClient httpClient, IMarkazorClientSession session) : IMarkazorDeploymentService
{
    public async Task<MarkazorDeploymentState> CheckAsync(MarkazorSiteCommit commit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commit);
        if (!commit.ChangesSite || commit.Sha.Length != 40 || !commit.Sha.All(char.IsAsciiHexDigit))
        {
            return MarkazorDeploymentState.Unknown;
        }

        // A completed job may have skipped deployment or targeted a preview.
        // Only a fresh response from the configured production site proves it is live.
        if (await IsLiveAsync(commit, cancellationToken).ConfigureAwait(false))
        {
            return MarkazorDeploymentState.Live;
        }

        try
        {
            MarkazorRepositoryStatus target = commit.Repository;
            MarkazorGitHubClientResult<GitHubWorkflowRunsResponse> result = await session.ExecuteGitHubAsync(
                (client, token, ct) => client.GetPushRunsAsync(commit.Sha, target.DefaultBranch, token, ct),
                target.ToRepositorySettings(), cancellationToken).ConfigureAwait(false);
            if (!result.Succeeded || result.Value?.Runs is not { } runs)
            {
                return MarkazorDeploymentState.Unknown;
            }

            string name = $"{target.Owner}/{target.Name}";
            GitHubWorkflowRunResponse? latest = null;
            foreach (GitHubWorkflowRunResponse run in runs)
            {
                if (run is not { Id: > 0, Event: "push", Path: not null }
                    || !string.Equals(run.Repository?.FullName, name, StringComparison.OrdinalIgnoreCase)
                    || run.HeadBranch != target.DefaultBranch
                    || !string.Equals(run.HeadSha, commit.Sha, StringComparison.OrdinalIgnoreCase)
                    || !IsAzureDeployment(run.Path))
                {
                    continue;
                }

                if (latest is not null && run.Path != latest.Path)
                {
                    // Several deployments use this branch. Do not guess which one owns the site.
                    return MarkazorDeploymentState.Unknown;
                }

                if (latest is null || run.Id > latest.Id)
                {
                    latest = run;
                }
            }

            return latest switch
            {
                { Status: "queued" or "waiting" or "requested" or "pending" or "in_progress" } => MarkazorDeploymentState.Pending,
                { Status: "completed", Conclusion: "failure" or "timed_out" or "cancelled" or "startup_failure" } => MarkazorDeploymentState.Failed,
                _ => MarkazorDeploymentState.Unknown,
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            return MarkazorDeploymentState.Unknown;
        }
    }

    private static bool IsAzureDeployment(string path) =>
        path.StartsWith(".github/workflows/azure-static-web-apps-", StringComparison.Ordinal)
        && (path.EndsWith(".yml", StringComparison.Ordinal) || path.EndsWith(".yaml", StringComparison.Ordinal));

    private async Task<bool> IsLiveAsync(MarkazorSiteCommit commit, CancellationToken cancellationToken)
    {
        if (httpClient.BaseAddress is not { } origin || commit.ProductionSite is not { IsAbsoluteUri: true } site
            || site.GetLeftPart(UriPartial.Authority) != origin.GetLeftPart(UriPartial.Authority))
        {
            return false;
        }

        try
        {
            Uri url = new(origin, $"/{MarkazorSiteCommit.RevisionPath}?check={Guid.NewGuid():N}");
            using HttpRequestMessage request = new(HttpMethod.Get, url);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.RequestMessage?.RequestUri != url)
            {
                return false;
            }

            string revision = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return revision.Trim() == commit.RevisionId;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }
}
