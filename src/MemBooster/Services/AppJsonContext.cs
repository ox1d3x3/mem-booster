using System.Text.Json.Serialization;

namespace MemBooster.Services;

/// <summary>
/// Serialisers generated at build time. Saves loading the reflection-based JSON machinery
/// for a couple of tiny state files, and keeps the app Native AOT compatible.
/// </summary>
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(PowerSession))]
internal sealed partial class AppJsonContext : JsonSerializerContext
{
}
