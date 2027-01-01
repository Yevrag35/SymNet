namespace SymNet.Analysis;

/// <summary>
/// Represents the projects of a loaded solution, and any problems and warnings found while loading it.
/// </summary>
/// <param name="SolutionPath">The full path of the solution file.</param>
/// <param name="LoadedAt">
/// The time that loading started. Changes made to the source after this time aren't reflected in any result.
/// </param>
/// <param name="Projects">The solution's projects, with one entry for each target framework.</param>
/// <param name="LoadProblems">
/// The reasons that results can be incomplete, or an empty list if none were detected, which doesn't mean that the
/// solution compiles.
/// </param>
/// <param name="LoadWarnings">
/// The warnings that MSBuild and Roslyn gave, which by themselves don't make results incomplete, or an empty list if
/// there are none.
/// </param>
/// <param name="Freshness">
/// The reason that results can be outdated, or <see langword="null"/> if no changed file was detected, which doesn't mean that
/// there is none.
/// </param>
/// <param name="FileChanges">
/// The files that have changed since the solution was loaded, or <see langword="null"/> if <paramref name="Freshness"/> is
/// <see langword="null"/>.
/// </param>
public sealed record SolutionOverview(
	string SolutionPath,
	DateTimeOffset LoadedAt,
	IReadOnlyList<ProjectSummary> Projects,
	IReadOnlyList<LoadProblem> LoadProblems,
	IReadOnlyList<LoadWarning> LoadWarnings,
	Freshness? Freshness,
	FileChanges? FileChanges);
