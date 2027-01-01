namespace SymNet.Analysis;

/// <summary>
/// Represents the members that a type declares.
/// </summary>
/// <param name="Type">The type.</param>
/// <param name="Members">
/// The members that appear in the type's source. Inherited members aren't included, and neither are members that the
/// compiler adds, such as a default constructor.
/// </param>
/// <param name="LoadProblemCount">
/// The number of problems detected while loading the solution. When it isn't zero, some signatures can contain unresolved
/// types. Zero doesn't mean that the solution compiles.
/// </param>
/// <param name="Freshness">
/// The reason that the result can be outdated, or <see langword="null"/> if no changed file was detected, which doesn't mean
/// that there is none.
/// </param>
public sealed record TypeMembersResult(
	TypeSummary Type,
	IReadOnlyList<MemberSummary> Members,
	int LoadProblemCount,
	Freshness? Freshness);
