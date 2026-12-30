namespace SymNet.Analysis;

/// <summary>
/// Represents a type declared in the solution.
/// </summary>
/// <param name="Id">The type's identity, which other queries accept.</param>
/// <param name="Name">The type's name, with its namespace, containing types, and type parameters.</param>
/// <param name="Kind">The kind of type, such as <c>Class</c>, <c>Struct</c>, or <c>Interface</c>.</param>
/// <param name="Accessibility">The type's declared accessibility.</param>
/// <param name="Locations">The places that declare the type, with one entry for each part of a partial type.</param>
public sealed record TypeSummary(
	SymbolIdentity Id,
	string Name,
	string Kind,
	string Accessibility,
	IReadOnlyList<SourceLocation> Locations);
