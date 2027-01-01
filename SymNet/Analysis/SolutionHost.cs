namespace SymNet.Analysis;

/// <summary>
/// Provides access to a single solution, which it loads when the first query needs it and then keeps in memory.
/// </summary>
/// <remarks>
/// <para>
/// Queries and reloads are thread-safe, and run one at a time. A reload waits for the current query to finish, so the
/// solution that a query is using is never disposed.
/// </para>
/// <para>
/// The solution doesn't follow changes on disk. Queries see the source as it was when the solution was last loaded, and
/// <see cref="LoadedSolution.Freshness"/> says whether files have changed since. Only <see cref="ReloadAsync"/> replaces the
/// solution.
/// </para>
/// <para>
/// The files are checked before a query runs, but not if a check started less than 50 milliseconds before the query was
/// requested, or later. A query therefore knows about every change that can be detected and was made at least 50
/// milliseconds before it. Once a change is certain to affect the solution, ordinary queries don't check again.
/// </para>
/// </remarks>
public sealed class SolutionHost : IDisposable
{
	/// <summary>
	/// The longest time before a query in which a change can go unnoticed.
	/// </summary>
	/// <remarks>
	/// A check takes a few milliseconds, which is more than many queries do. This is long enough to make that insignificant
	/// when queries follow each other closely, and too short for a client to change a file and ask about it in between.
	/// </remarks>
	internal static readonly TimeSpan MaxDetectionDelay = TimeSpan.FromMilliseconds(50);

	// Never disposed: SemaphoreSlim only needs that when AvailableWaitHandle is used, and a query that is still
	// finishing during shutdown has to be able to release it.
	private readonly SemaphoreSlim _gate = new(1, 1);
	private readonly string _solutionPath;
	private readonly TimeProvider _time;

	// The time that the last check of the current solution started, or null if its files haven't been checked yet.
	private long? _checkedAt;
	private LoadedSolution? _current;

	/// <summary>
	/// Initializes a new <see cref="SolutionHost"/> instance for a solution file, without loading it.
	/// </summary>
	/// <param name="solutionPath">The path of the solution file.</param>
	public SolutionHost(string solutionPath)
		: this(solutionPath, TimeProvider.System)
	{
	}

	/// <summary>
	/// Initializes a new <see cref="SolutionHost"/> instance for a solution file and a clock, without loading the solution.
	/// </summary>
	/// <param name="solutionPath">The path of the solution file.</param>
	/// <param name="time">The clock that decides when to check the files again, which only tests replace.</param>
	internal SolutionHost(string solutionPath, TimeProvider time)
	{
		_solutionPath = solutionPath;
		_time = time;
	}

	/// <summary>
	/// Gets the projects of the solution, with everything that is known about problems and changed files, loading the solution
	/// first if necessary.
	/// </summary>
	/// <remarks>
	/// This always checks the files, even when the solution is known to be outdated, so that the list of changes is complete.
	/// </remarks>
	/// <param name="cancellationToken">The token that cancels waiting, loading, and checking the files.</param>
	/// <returns>The overview.</returns>
	/// <exception cref="AnalysisException">Thrown when the solution can't be loaded.</exception>
	/// <exception cref="OperationCanceledException">Thrown when the operation is canceled.</exception>
	public Task<SolutionOverview> GetOverviewAsync(CancellationToken cancellationToken)
	{
		return this.QueryAsync(
			static loaded => Task.FromResult(SolutionQueries.GetOverview(loaded)),
			alwaysCheck: true,
			cancellationToken);
	}

	/// <summary>
	/// Runs a query against the solution, loading the solution first if necessary.
	/// </summary>
	/// <remarks>
	/// The query always runs, whether or not files have changed.
	/// </remarks>
	/// <typeparam name="TResult">The type of the query's result.</typeparam>
	/// <param name="query">
	/// The query to run. The solution that it receives is only valid until the query completes, so the result must not
	/// refer to it.
	/// </param>
	/// <param name="cancellationToken">The token that cancels waiting, loading, and checking the files.</param>
	/// <returns>The query's result.</returns>
	/// <exception cref="AnalysisException">
	/// Thrown when the solution can't be loaded, or by the query. In the second case, the message also says whether the reason
	/// can be that the solution is outdated.
	/// </exception>
	/// <exception cref="OperationCanceledException">Thrown when the operation is canceled.</exception>
	public Task<TResult> QueryAsync<TResult>(
		Func<LoadedSolution, Task<TResult>> query,
		CancellationToken cancellationToken)
	{
		return this.QueryAsync(query, alwaysCheck: false, cancellationToken);
	}

	/// <summary>
	/// Loads the solution again from disk, and replaces the loaded one with it.
	/// </summary>
	/// <remarks>
	/// If loading fails or is canceled, queries keep using the previous solution. Its files are still checked, so its
	/// <see cref="LoadedSolution.Freshness"/> says whether its results can be outdated. Until the new solution is complete, both
	/// are in memory.
	/// </remarks>
	/// <param name="cancellationToken">The token that cancels waiting and loading.</param>
	/// <returns>The task that completes when the solution has been loaded.</returns>
	/// <exception cref="AnalysisException">
	/// Thrown when the solution can't be loaded. The message also says whether the previous one is still in use.
	/// </exception>
	/// <exception cref="OperationCanceledException">Thrown when the operation is canceled.</exception>
	public async Task ReloadAsync(CancellationToken cancellationToken)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			LoadedSolution replacement = await this.LoadAsync(cancellationToken).ConfigureAwait(false);
			_current?.Dispose();
			_current = replacement;
		}
		catch (AnalysisException exception) when (_current is not null)
		{
			throw new AnalysisException(
				$"{exception.Message} The solution that was loaded before is still in use, so results don't include later changes.",
				exception);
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

	/// <summary>
	/// Describes to a client why a query that failed could work after a reload.
	/// </summary>
	/// <param name="freshness">What is known about the files of the solution.</param>
	/// <returns>The sentence to end a message with.</returns>
	private static string Describe(Freshness freshness)
	{
		return freshness switch
		{
			Freshness.Stale =>
				"Files have changed since the solution was loaded, which can be the reason. Reload the solution to use the current files.",
			Freshness.PossiblyStale =>
				"Files that can belong to the solution have changed since it was loaded, which can be the reason. Reload the solution "
					+ "to use the current files.",
			_ =>
				"Some files couldn't be checked for changes since the solution was loaded, so it can be outdated.",
		};
	}

	/// <summary>
	/// Loads the solution, and makes the next query check its files, whether or not this succeeds.
	/// </summary>
	/// <param name="cancellationToken">The token that cancels loading.</param>
	/// <returns>The solution.</returns>
	private Task<LoadedSolution> LoadAsync(CancellationToken cancellationToken)
	{
		_checkedAt = null;

		return LoadedSolution.LoadAsync(_solutionPath, cancellationToken);
	}

	/// <summary>
	/// Checks the files of the solution if that is necessary, and then runs a query.
	/// </summary>
	/// <typeparam name="TResult">The type of the query's result.</typeparam>
	/// <param name="query">The query to run.</param>
	/// <param name="alwaysCheck">
	/// Whether to check every file, even if a check just ran or the solution is already known to be outdated.
	/// </param>
	/// <param name="cancellationToken">The token that cancels waiting, loading, and checking the files.</param>
	/// <returns>The query's result.</returns>
	/// <exception cref="AnalysisException">Thrown when the solution can't be loaded, or by the query.</exception>
	/// <exception cref="OperationCanceledException">Thrown when the operation is canceled.</exception>
	private async Task<TResult> QueryAsync<TResult>(
		Func<LoadedSolution, Task<TResult>> query,
		bool alwaysCheck,
		CancellationToken cancellationToken)
	{
		// What counts is when the client asked. A check that starts while this waits for other queries is recent enough, so
		// queries that arrive together share one.
		long requestedAt = _time.GetTimestamp();
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			_current ??= await this.LoadAsync(cancellationToken).ConfigureAwait(false);
			if (alwaysCheck
				|| (_current.Freshness != Freshness.Stale
					&& (_checkedAt is not long checkedAt || _time.GetElapsedTime(checkedAt, requestedAt) >= MaxDetectionDelay)))
			{
				long startedAt = _time.GetTimestamp();
				await _current.CheckFilesAsync(findAll: alwaysCheck, cancellationToken).ConfigureAwait(false);
				_checkedAt = startedAt;
			}

			try
			{
				return await query(_current).ConfigureAwait(false);
			}
			catch (AnalysisException exception) when (_current.Freshness is Freshness freshness)
			{
				throw new AnalysisException($"{exception.Message} {Describe(freshness)}", exception);
			}
		}
		finally
		{
			_ = _gate.Release();
		}
	}
}
