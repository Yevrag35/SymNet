using Microsoft.CodeAnalysis;

namespace SymNet.Analysis;

/// <summary>
/// Provides the questions that can be asked about a loaded solution.
/// </summary>
/// <remarks>
/// Results are plain data. They hold no Roslyn objects, so keeping one doesn't keep the solution in memory.
/// </remarks>
public static class SolutionQueries
{
	/// <summary>
	/// Gets the projects of a solution and the problems found while loading it.
	/// </summary>
	/// <param name="loaded">The solution to describe.</param>
	/// <returns>The overview, with one project entry for each target framework.</returns>
	public static SolutionOverview GetOverview(LoadedSolution loaded)
	{
		Solution solution = loaded.Solution;

		ProjectSummary[] projects = [.. solution.Projects
			.Select(project => new ProjectSummary(
				loaded.GetIdentity(project),
				project.AssemblyName,
				project.Language,
				[.. project.ProjectReferences
					.Select(reference => solution.GetProject(reference.ProjectId))
					.OfType<Project>()
					.Select(loaded.GetIdentity)]))
			.OrderBy(static project => project.Id.ToString(), StringComparer.Ordinal)];

		return new SolutionOverview(loaded.FullPath, loaded.LoadedAt, projects, loaded.Problems);
	}
}
