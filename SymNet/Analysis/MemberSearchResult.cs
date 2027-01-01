namespace SymNet.Analysis;

/// <summary>
/// Represents the members that match a search.
/// </summary>
/// <param name="TotalMatches">
/// The number of members that match, which is higher than the number returned when the search reached its limit.
/// </param>
/// <param name="TotalExactMatches">
/// The number of those members whose whole name is the search text. When it is zero, the name of every member returned
/// only contains the text.
/// </param>
/// <param name="Members">The matching members, with exact name matches first.</param>
/// <param name="LoadProblemCount">
/// The number of problems detected while loading the solution. When it isn't zero, matches can be missing. Zero doesn't
/// mean that the solution compiles.
/// </param>
/// <param name="Freshness">
/// The reason that the result can be outdated, or <see langword="null"/> if no changed file was detected, which doesn't mean
/// that there is none.
/// </param>
public sealed record MemberSearchResult(
	int TotalMatches,
	int TotalExactMatches,
	IReadOnlyList<MemberMatch> Members,
	int LoadProblemCount,
	Freshness? Freshness);
