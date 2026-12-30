using System.Text.Json.Serialization;

namespace SymNet.Analysis;

/// <summary>
/// Represents the references in one source file.
/// </summary>
/// <param name="File">The file's path, relative to the solution's folder, with forward slashes.</param>
/// <param name="IsSourceGenerated">
/// <see langword="true"/> if a source generator produced the file while the solution was compiled, in which case it
/// usually doesn't exist on disk; otherwise, <see langword="false"/>, which JSON leaves out.
/// </param>
/// <param name="Containers">The members and types that contain the references.</param>
public sealed record FileReferences(
	string File,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsSourceGenerated,
	IReadOnlyList<ContainerReferences> Containers);
