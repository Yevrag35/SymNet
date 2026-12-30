using System.Text.Json.Serialization;

namespace SymNet.Analysis;

/// <summary>
/// Represents the unresolved uses of a name in one source file.
/// </summary>
/// <param name="Project">The project and target framework whose compilation contains the file.</param>
/// <param name="File">The file's path, relative to the solution's folder, with forward slashes.</param>
/// <param name="IsSourceGenerated">
/// <see langword="true"/> if a source generator produced the file while the solution was compiled, in which case it
/// usually doesn't exist on disk; otherwise, <see langword="false"/>, which JSON leaves out.
/// </param>
/// <param name="Uses">The places that use the name, ordered by position.</param>
public sealed record UnresolvedFile(
	ProjectIdentity Project,
	string File,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsSourceGenerated,
	IReadOnlyList<UnresolvedReference> Uses);
