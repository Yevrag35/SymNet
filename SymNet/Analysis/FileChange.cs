using System.Text.Json.Serialization;

namespace SymNet.Analysis;

/// <summary>
/// Represents a file that has changed since a solution was loaded.
/// </summary>
/// <param name="File">The file's path, relative to the solution's folder, with forward slashes.</param>
/// <param name="Change">How the file has changed.</param>
/// <param name="IsPossible">
/// <see langword="true"/> if only loading the solution again shows whether the change affects it, such as for a new source
/// file that the project can exclude; otherwise, <see langword="false"/>, which JSON leaves out.
/// </param>
public sealed record FileChange(
	string File,
	FileChangeKind Change,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsPossible);
