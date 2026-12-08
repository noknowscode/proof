using System.Text.Json;
using Microsoft.Extensions.Options;
using Proof.Domain;
using Proof.Models;
using Windows.Storage;

namespace Proof.Services;

/// <summary>
/// Persists the inspection record (both parts and the audit trail) on this device as one JSON file in
/// <c>ApplicationData.Current.LocalFolder</c>: a real folder on desktop, IndexedDB-backed (IDBFS) on WebAssembly.
/// </summary>
/// <remarks>
/// WORKAROUND(Uno.Extensions.Storage UseStorage registers InMemoryKeyValueStorage on net10.0-desktop): the documented
/// default (ApplicationData settings) was not what resolved, so writes vanished on restart. Remove when
/// UseStorage() resolves a persistent IKeyValueStorage on the desktop head (checked on Uno.Sdk 7.0.22, Extensions 8.0.1).
/// </remarks>
public interface IRecordStore
{
    /// <summary>The stored record, or null when nothing has been saved yet.</summary>
    ValueTask<RecordSnapshot?> LoadAsync(CancellationToken ct);
    ValueTask SaveAsync(RecordSnapshot record, CancellationToken ct);
}

public sealed class RecordStore(IOptions<RecordsConfig> config) : IRecordStore
{
    private const string FileName = "record.v1.json";
    private int _loads;

    public async ValueTask<RecordSnapshot?> LoadAsync(CancellationToken ct)
    {
        if (Interlocked.Increment(ref _loads) <= config.Value.FailLoads)
        {
            await Task.Delay(300, ct);
            throw new IOException("Simulated storage failure (RecordsConfig.FailLoads)");
        }
        // Any StorageFolder call waits for the WebAssembly file system to restore from IndexedDB first.
        var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(FileName, CreationCollisionOption.OpenIfExists);
        var json = await FileIO.ReadTextAsync(file);
        return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize(json, RecordJson.Default.RecordSnapshot);
    }

    public async ValueTask SaveAsync(RecordSnapshot record, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(record, RecordJson.Default.RecordSnapshot);
        var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(FileName, CreationCollisionOption.ReplaceExisting);
        await FileIO.WriteTextAsync(file, json);
    }
}
