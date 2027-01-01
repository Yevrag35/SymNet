namespace SymNet.Analysis;

/// <summary>
/// Represents a type or a member of the solution that documentation refers to.
/// </summary>
/// <param name="Name">
/// The name, exactly as the documentation has it. If different symbols would have the same name there, it also has parameter
/// types, a namespace, or a file. If the author gave the reference a text of its own, the documentation has that text instead.
/// </param>
/// <param name="Id">
/// The identity of the type or the member, or <see langword="null"/> if <paramref name="Candidates"/> has several.
/// </param>
/// <param name="Candidates">
/// Everything that an ambiguous reference can mean, or <see langword="null"/> if it isn't ambiguous. At least one of them is
/// declared in the solution.
/// </param>
public sealed record DocumentationReference(
	string Name,
	SymbolIdentity? Id,
	IReadOnlyList<ReferenceCandidate>? Candidates);
