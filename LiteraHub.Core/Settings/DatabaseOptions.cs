namespace LiteraHub.Core.Settings;

public sealed class DatabaseOptions
{
    public string Server { get; init; } = ".\\SQLEXPRESS";
    // Retained for compatibility with older configuration callers. Bootstrap never uses it.
    public string? FallbackServer { get; init; }
    public string Name { get; init; } = "LiteraHub";
}