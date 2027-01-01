namespace SymNet.Analysis;

/// <summary>
/// Represents a file or folder that couldn't be checked for changes.
/// </summary>
/// <param name="Path">The path, relative to the solution's folder, with forward slashes.</param>
/// <param name="Reason">The reason that it couldn't be checked.</param>
public sealed record UnverifiedPath(string Path, string Reason);
