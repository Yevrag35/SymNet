namespace SymNet.Analysis;

/// <summary>
/// Represents what a <see cref="SolutionHost"/> has to know about a query, apart from its result.
/// </summary>
/// <remarks>
/// These members don't depend on the type of the result, so they aren't part of <see cref="ISolutionQuery{TResult}"/>. Queries
/// whose results are objects share compiled code for that type argument, and a static member of the generic interface would have
/// to be looked up there in every call. Here, the JIT knows the members of the query that it compiles the host for.
/// </remarks>
public interface ISolutionQuery
{
	/// <summary>
	/// Gets a value that indicates whether the host checks every file of the solution before it runs the query.
	/// </summary>
	/// <value>
	/// <see langword="true"/> to check every file, even if a check just ran or the solution is already known to be outdated;
	/// otherwise, <see langword="false"/>, which is the default, to only check as much as it takes to know whether the result
	/// can be outdated.
	/// </value>
	static virtual bool ChecksEveryFile => false;

	/// <summary>
	/// Creates the exception that the caller of the host gets in place of one that explains why there is no result.
	/// </summary>
	/// <remarks>
	/// This lets a caller with exceptions of its own use them without awaiting the result a second time.
	/// </remarks>
	/// <param name="exception">
	/// The exception, which comes from loading the solution or from the query. Its message is complete.
	/// </param>
	/// <returns>
	/// The exception to throw instead, or <see langword="null"/>, which is the default, to leave the original one as it is.
	/// </returns>
	static virtual Exception? Translate(AnalysisException exception)
	{
		return null;
	}
}

/// <summary>
/// Represents a question about a solution, together with its arguments, that a <see cref="SolutionHost"/> can run.
/// </summary>
/// <remarks>
/// Queries are structs. The host keeps one in the state of the call that runs it, so a query needs no object of its own, and no
/// delegate to call it through.
/// </remarks>
/// <typeparam name="TResult">The type of the query's result.</typeparam>
public interface ISolutionQuery<TResult> : ISolutionQuery
{
	/// <summary>
	/// Runs the query.
	/// </summary>
	/// <param name="loaded">
	/// The solution to query. It is only valid until the returned task completes, so the result must not refer to it.
	/// </param>
	/// <param name="cancellationToken">The token that cancels the query.</param>
	/// <returns>The query's result.</returns>
	/// <exception cref="AnalysisException">Thrown when the query has no result for a reason that the caller can act on.</exception>
	Task<TResult> RunAsync(LoadedSolution loaded, CancellationToken cancellationToken);
}
