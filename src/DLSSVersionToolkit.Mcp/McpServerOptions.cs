namespace DLSSVersionToolkit.Mcp;

/// <summary>
/// Runtime configuration for the local stdio MCP server.
/// Defaults to read-only mode so AI clients can safely inspect DLSS versions, feeds, and
/// game profiles without modifying NVIDIA driver settings unless explicitly opted in.
/// </summary>
public sealed class McpServerOptions
{
    public bool AllowWrite { get; init; }
}
