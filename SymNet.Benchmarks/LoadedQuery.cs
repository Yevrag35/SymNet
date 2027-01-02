using SymNet.Analysis;

namespace SymNet.Benchmarks;

/// <summary>
/// Represents a query for the solution itself, which stays valid for as long as nothing reloads it or disposes its host.
/// </summary>
internal readonly record struct LoadedQuery : ISolutionQuery<LoadedSolution>
{
	/// <inheritdoc/>
	public Task<LoadedSolution> RunAsync(LoadedSolution loaded, CancellationToken cancellationToken)
	{
		return Task.FromResult(loaded);
	}
}
