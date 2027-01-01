namespace SymNet.Analysis;

/// <summary>
/// Represents the types that match a search.
/// </summary>
/// <param name="TotalMatches">
/// The number of types that match, which is higher than the number returned when the search reached its limit.
/// </param>
/// <param name="TotalExactMatches">
/// The number of those types whose whole name is the search text. When it is zero, the name of every type returned only
/// contains the text.
/// </param>
/// <param name="Types">The matching types, with exact name matches first.</param>
/// <param name="LoadProblemCount">
/// The number of problems detected while loading the solution. When it isn't zero, matches can be missing. Zero doesn't
/// mean that the solution compiles.
/// </param>
/// <param name="Freshness">
/// The reason that the result can be outdated, or <see langword="null"/> if no changed file was detected, which doesn't mean
/// that there is none.
/// </param>
public sealed record TypeSearchResult(
	int TotalMatches,
	int TotalExactMatches,
	IReadOnlyList<TypeSummary> Types,
	int LoadProblemCount,
	Freshness? Freshness);
