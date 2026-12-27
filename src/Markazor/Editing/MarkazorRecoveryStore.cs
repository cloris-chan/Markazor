using System.Text.Json;
using Microsoft.JSInterop;

namespace Markazor.Editing;

internal sealed class MarkazorRecoveryStore(IJSObjectReference module, string scope)
{
    public string Scope { get; } = scope;

    public async Task<MarkazorRecoveryEntry[]> ListAsync()
    {
        string json = await module.InvokeAsync<string>("listDrafts", Scope).ConfigureAwait(false);
        return JsonSerializer.Deserialize(json, MarkazorRecoveryJsonContext.Default.MarkazorRecoveryEntryArray) ?? [];
    }

    public async Task<MarkazorRecoverySnapshot?> ReadAsync(MarkazorRecoveryEntry source)
    {
        string? json = await module.InvokeAsync<string?>("readDraft", Scope, source.Id, source.Revision).ConfigureAwait(false);
        return json is null ? null : JsonSerializer.Deserialize(json, MarkazorRecoveryJsonContext.Default.MarkazorRecoverySnapshot);
    }

    public ValueTask<byte[]?> ReadImageAsync(MarkazorRecoveryEntry source, string path) =>
        module.InvokeAsync<byte[]?>("readImage", Scope, source.Id, source.Revision, path);

    public ValueTask<bool> RemoveAsync(string id, int revision) =>
        module.InvokeAsync<bool>("removeDraft", Scope, id, revision);

    public ValueTask<string> SaveAsync(string id, int revision, MarkazorRecoverySnapshot snapshot, MarkazorRecoveryEntry? source) =>
        module.InvokeAsync<string>("saveDraft", Scope, id, revision,
            JsonSerializer.Serialize(snapshot, MarkazorRecoveryJsonContext.Default.MarkazorRecoverySnapshot), source?.Id, source?.Revision);
}

// Never take ownership of a different tab's key. When a saved copy is restored,
// the first successful local write consumes that version in the same transaction.
internal sealed class MarkazorLocalDraft(MarkazorRecoveryStore store, MarkazorRecoveryEntry? restored = null)
{
    private Task pending = Task.CompletedTask;
    private int savedRevision;
    private MarkazorRecoveryEntry? source = restored;

    public string Id { get; } = Guid.NewGuid().ToString("N");

    public string Scope => store.Scope;

    public bool Owns(MarkazorRecoveryEntry copy) =>
        Id == copy.Id || source is not null && source.Id == copy.Id && source.Revision == copy.Revision;

    public async Task<string> SaveAsync(int revision, MarkazorRecoverySnapshot snapshot)
    {
        Task<string> write = WriteAsync(pending, revision, snapshot);
        pending = write;
        return await write.ConfigureAwait(false);
    }

    private async Task<string> WriteAsync(Task previous, int revision, MarkazorRecoverySnapshot snapshot)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        string result = await store.SaveAsync(Id, revision, snapshot, source).ConfigureAwait(false);
        if (result is "saved" or "missing")
        {
            savedRevision = revision;
            source = null;
        }

        return result;
    }

    public async Task ClearAsync()
    {
        await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (savedRevision > 0)
        {
            await store.RemoveAsync(Id, savedRevision).ConfigureAwait(false);
        }

        if (source is not null)
        {
            await store.RemoveAsync(source.Id, source.Revision).ConfigureAwait(false);
        }
    }
}
