namespace SymNet.Analysis;

/// <summary>
/// Provides access to a single solution, which it loads when the first query needs it and then keeps in memory.
/// </summary>
/// <remarks>
/// <para>
/// The members are thread-safe. Queries run one at a time.
/// </para>
/// </remarks>
public sealed class SolutionHost : IDisposable
{
	// Never disposed: SemaphoreSlim only needs that when AvailableWaitHandle is used, and a query that is still
	// finishing during shutdown has to be able to release it.
	private readonly SemaphoreSlim _gate = new(1, 1);
	private readonly string _solutionPath;
	private LoadedSolution? _current;

	/// <summary>
	/// Initializes a new <see cref="SolutionHost"/> instance for a solution file, without loading it.
	/// </summary>
	/// <param name="solutionPath">The path of the solution file.</param>
	public SolutionHost(string solutionPath)
	{
		_solutionPath = solutionPath;
	}

	/// <summary>
	/// Runs a query against the solution, loading the solution first if necessary.
	/// </summary>
	/// <typeparam name="TResult">The type of the query's result.</typeparam>
	/// <param name="query">
	/// The query to run. The solution that it receives is only valid until the query completes, so the result must not
	/// refer to it.
	/// </param>
	/// <param name="cancellationToken">The token that cancels waiting and loading.</param>
	/// <returns>The query's result.</returns>
	/// <exception cref="AnalysisException">Thrown when the solution can't be loaded.</exception>
	/// <exception cref="OperationCanceledException">Thrown when the operation is canceled.</exception>
	public async Task<TResult> QueryAsync<TResult>(
		Func<LoadedSolution, Task<TResult>> query,
		CancellationToken cancellationToken)
	{
		await _gate.WaitAsync(cancellationToken);
		try
		{
			_current ??= await LoadedSolution.LoadAsync(_solutionPath, cancellationToken);

			return await query(_current);
		}
		finally
		{
			_ = _gate.Release();
		}
	}

	/// <summary>
	/// Releases the loaded solution, if there is one.
	/// </summary>
	public void Dispose()
	{
		_current?.Dispose();
	}
}
