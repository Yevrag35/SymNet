namespace SymNet.Analysis;

/// <summary>
/// Represents the references in one member, or in the parts of a type that aren't in a member.
/// </summary>
/// <remarks>
/// Together with the project, the documentation ID and the source file make up the <see cref="SymbolIdentity"/> of the
/// member or type.
/// </remarks>
/// <param name="DocumentationId">
/// The documentation comment ID of the member, or of the type if the references aren't in a member. It is
/// <see langword="null"/> if they aren't in a type either, such as in a using directive.
/// </param>
/// <param name="SourceFile">
/// The source file if this is a type with <see langword="file"/> accessibility, or is declared in one; otherwise,
/// <see langword="null"/>.
/// </param>
/// <param name="References">The references, ordered by position.</param>
public sealed record ContainerReferences(
	string? DocumentationId,
	string? SourceFile,
	IReadOnlyList<ReferenceSummary> References);
