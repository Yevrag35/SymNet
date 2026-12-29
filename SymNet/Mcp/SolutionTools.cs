using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using SymNet.Analysis;

namespace SymNet.Mcp;

/// <summary>
/// Provides the MCP tools that answer questions about the solution that the server was started with.
/// </summary>
/// <remarks>
/// The descriptions in the attributes are sent to the client. They are what a model reads to choose a tool and fill in
/// its arguments.
/// </remarks>
public sealed class SolutionTools
{
	private readonly SolutionHost _host;

	/// <summary>
	/// Initializes a new <see cref="SolutionTools"/> instance that queries the specified host.
	/// </summary>
	/// <param name="host">The host of the solution to query.</param>
	public SolutionTools(SolutionHost host)
	{
		_host = host;
	}

	/// <summary>
	/// Lists the projects of the solution.
	/// </summary>
	/// <param name="cancellationToken">The token that cancels the call.</param>
	/// <returns>The projects and the problems found while loading them.</returns>
	/// <exception cref="McpException">Thrown when the solution can't be loaded.</exception>
	[McpServerTool(Name = "list_projects", ReadOnly = true, OpenWorld = false)]
	[Description("""
		Lists the projects of the loaded .NET solution, with their assemblies and project references. A project that
		targets several frameworks appears once for each, because conditional compilation can make them differ.
		Also reports loadProblems: when there are any, results from every tool can be incomplete.
		""")]
	public Task<SolutionOverview> ListProjectsAsync(CancellationToken cancellationToken)
	{
		return this.QueryAsync(static loaded => Task.FromResult(SolutionQueries.GetOverview(loaded)), cancellationToken);
	}

	/// <summary>
	/// Runs a query and passes the message of an expected failure on to the client.
	/// </summary>
	/// <remarks>
	/// The MCP SDK only shows the client the message of an <see cref="McpException"/>. It replaces the message of any
	/// other exception with generic text.
	/// </remarks>
	/// <typeparam name="TResult">The type of the query's result.</typeparam>
	/// <param name="query">The query to run.</param>
	/// <param name="cancellationToken">The token that cancels the query.</param>
	/// <returns>The query's result.</returns>
	/// <exception cref="McpException">Thrown when the query fails for a reason that the client can act on.</exception>
	private async Task<TResult> QueryAsync<TResult>(
		Func<LoadedSolution, Task<TResult>> query,
		CancellationToken cancellationToken)
	{
		try
		{
			return await _host.QueryAsync(query, cancellationToken);
		}
		catch (AnalysisException exception)
		{
			throw new McpException(exception.Message, exception);
		}
	}
}
