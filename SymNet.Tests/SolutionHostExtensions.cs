using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Lets a test ask a host about its solution with a lambda, in place of a type for each question.
/// </summary>
internal static class SolutionHostExtensions
{
	public static Task<SolutionOverview> GetOverviewAsync(this SolutionHost host, CancellationToken cancellationToken)
	{
		return host.QueryAsync<OverviewQuery, SolutionOverview>(default, cancellationToken);
	}

	public static Task<TResult> QueryAsync<TResult>(
		this SolutionHost host,
		Func<LoadedSolution, Task<TResult>> query,
		CancellationToken cancellationToken)
	{
		return host.QueryAsync<DelegateQuery<TResult>, TResult>(new(query), cancellationToken);
	}

	private readonly record struct DelegateQuery<TResult>(Func<LoadedSolution, Task<TResult>> Query) : ISolutionQuery<TResult>
	{
		public Task<TResult> RunAsync(LoadedSolution loaded, CancellationToken cancellationToken)
		{
			return this.Query(loaded);
		}
	}

	private readonly record struct OverviewQuery : ISolutionQuery<SolutionOverview>
	{
		public static bool ChecksEveryFile => true;

		public Task<SolutionOverview> RunAsync(LoadedSolution loaded, CancellationToken cancellationToken)
		{
			return Task.FromResult(SolutionQueries.GetOverview(loaded));
		}
	}
}
