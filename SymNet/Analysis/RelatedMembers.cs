namespace SymNet.Analysis;

/// <summary>
/// Represents the members of one project that have the same relation to another member through inheritance.
/// </summary>
/// <param name="Relation">
/// What the other member does with these: <c>Implements</c>, <c>Overrides</c>, <c>ImplementedBy</c>, or
/// <c>OverriddenBy</c>.
/// </param>
/// <param name="Project">
/// The project and target framework that declares these members, or <see langword="null"/> if they are declared outside
/// the solution, such as in .NET or a package.
/// </param>
/// <param name="SourceFile">
/// The source file if these members are declared in a type with <see langword="file"/> accessibility; otherwise,
/// <see langword="null"/>.
/// </param>
/// <param name="DocumentationIds">The documentation comment IDs of these members.</param>
public sealed record RelatedMembers(
	string Relation,
	ProjectIdentity? Project,
	string? SourceFile,
	IReadOnlyList<string> DocumentationIds);
