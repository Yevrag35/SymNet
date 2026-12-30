namespace SymNet.Analysis;

/// <summary>
/// Represents the places that refer to a type or a member.
/// </summary>
/// <param name="Symbol">The type or the member.</param>
/// <param name="TotalReferences">
/// The number of references, which is higher than the number returned when the search reached its limit.
/// </param>
/// <param name="References">
/// The references to exactly this type or member. A type's references include the uses of its constructors. A member's
/// don't include the uses of the members in <paramref name="RelatedMembers"/>.
/// </param>
/// <param name="RelatedMembers">
/// The members that this one directly implements or overrides, and the ones that directly implement or override it. A
/// call to a member that this one implements or overrides can run this one.
/// </param>
/// <param name="TotalUnresolved">
/// The number of unresolved uses of the name, or <see langword="null"/> if they weren't looked for.
/// </param>
/// <param name="Unresolved">
/// The places that use the same name without the compiler knowing what it refers to, any of which can be a reference that
/// is missing from <paramref name="References"/>. It is <see langword="null"/> if they weren't looked for, either
/// because that wasn't requested or because code uses the symbol without a name, such as an operator.
/// </param>
/// <param name="LoadProblemCount">
/// The number of problems detected while loading the solution. When it isn't zero, references can be missing. Zero doesn't
/// mean that the solution compiles.
/// </param>
public sealed record ReferencesResult(
	SymbolSummary Symbol,
	int TotalReferences,
	IReadOnlyList<ReferenceSummary> References,
	IReadOnlyList<RelatedMember> RelatedMembers,
	int? TotalUnresolved,
	IReadOnlyList<UnresolvedReference>? Unresolved,
	int LoadProblemCount);
