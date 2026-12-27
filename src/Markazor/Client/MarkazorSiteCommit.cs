using System.Security.Cryptography;
using System.Text;
using Markazor.Core.Setup;

namespace Markazor.Client;

public sealed record MarkazorSiteCommit(MarkazorRepositoryStatus Repository, string Sha, bool ChangesSite, Uri? ProductionSite)
{
    public const string RevisionPath = "_markazor/revision.txt";

    public Uri CommitUrl => new($"{RepositoryUrl}/commit/{Uri.EscapeDataString(Sha)}");

    public Uri ActionsUrl => new($"{RepositoryUrl}/actions");

    private string RepositoryUrl => $"https://github.com/{Uri.EscapeDataString(Repository.Owner)}/{Uri.EscapeDataString(Repository.Name)}";

    public string RevisionId => GetRevisionId($"{Repository.Owner}/{Repository.Name}", Repository.DefaultBranch, Sha);

    public static MarkazorSiteCommit? FromWrite(MarkazorRepositoryStatus? repository, string? sha, bool changesSite, Uri? productionSite)
    {
        return repository is not null && !string.IsNullOrWhiteSpace(sha)
            ? new(repository, sha, changesSite, productionSite)
            : null;
    }

    // Publish an opaque identifier. The browser can verify a specific push without
    // exposing a private repository name, ref or commit in the static web root.
    public static string GetRevisionId(string repository, string branch, string sha)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repository);
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        ArgumentException.ThrowIfNullOrWhiteSpace(sha);
        string value = $"{repository.ToUpperInvariant()}\n{branch}\n{sha.ToUpperInvariant()}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }
}
