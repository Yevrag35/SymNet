using System.Text.Json.Serialization;

namespace SymNet.Analysis;

/// <summary>
/// Represents a place in the source code where a symbol is declared.
/// </summary>
/// <param name="File">The file's path, relative to the solution's folder, with forward slashes.</param>
/// <param name="Line">The line number, starting from one.</param>
/// <param name="IsSourceGenerated">
/// <see langword="true"/> if a source generator produced the file while the solution was compiled, in which case it
/// usually doesn't exist on disk; otherwise, <see langword="false"/>, which JSON leaves out.
/// </param>
public sealed record SourceLocation(
	string File,
	int Line,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsSourceGenerated);
