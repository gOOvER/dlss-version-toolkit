namespace DLSSVersionToolkit.Core.Models;

using System.Text.Json.Serialization;
using DLSSVersionToolkit.Core.Services;

/// <summary>
/// Source-generated System.Text.Json metadata for all persisted toolkit models.
/// Eliminates runtime reflection overhead on startup and save paths in .NET 10.
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(OverrideManifest))]
[JsonSerializable(typeof(DrsBaseline))]
[JsonSerializable(typeof(OverrideBaseline))]
[JsonSerializable(typeof(ProfileIndex))]
[JsonSerializable(typeof(UpdateRunReport))]
[JsonSerializable(typeof(PinnedGameProfiles))]
internal partial class ToolkitJsonContext : JsonSerializerContext;
