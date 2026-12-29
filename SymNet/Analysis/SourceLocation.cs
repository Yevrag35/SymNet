namespace SymNet.Analysis;

/// <summary>
/// Represents a place in the source code where a symbol is declared.
/// </summary>
/// <param name="File">The file's path, relative to the solution's folder, with forward slashes.</param>
/// <param name="Line">The line number, starting from one.</param>
public sealed record SourceLocation(string File, int Line);
