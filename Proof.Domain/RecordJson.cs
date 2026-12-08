using System.Text.Json.Serialization;

namespace Proof.Domain;

/// <summary>Source-generated JSON metadata for the stored record (no reflection, so it survives trimming on WebAssembly).</summary>
[JsonSourceGenerationOptions(IgnoreReadOnlyProperties = true)]
[JsonSerializable(typeof(RecordSnapshot))]
public sealed partial class RecordJson : JsonSerializerContext;
