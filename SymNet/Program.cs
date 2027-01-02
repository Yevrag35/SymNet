using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SymNet.Analysis;
using SymNet.Mcp;

namespace SymNet;

/// <summary>
/// Provides the application's entry point.
/// </summary>
internal static class Program
{
	/// <summary>
	/// Runs the MCP server for one solution until the client disconnects.
	/// </summary>
	/// <param name="args">The command-line arguments, which must be only the path of the solution file.</param>
	/// <returns>Zero when the server stops normally, or one when the arguments aren't valid.</returns>
	private static async Task<int> Main(string[] args)
	{
		if (args.Length != 1)
		{
			await Console.Error.WriteLineAsync("Usage: SymNet <path of a .slnx or .sln file>");
			return 1;
		}

		string solutionPath = Path.GetFullPath(args[0]);
		if (!File.Exists(solutionPath))
		{
			await Console.Error.WriteLineAsync($"The solution file '{solutionPath}' doesn't exist.");
			return 1;
		}

		// Standard output carries the MCP messages, and the transport writes to the underlying stream directly. This
		// sends any other Console.Write, such as one in a source generator of the analyzed solution, to standard error.
		Console.SetOut(Console.Error);

		// The usual builder also reads appsettings.json from the current directory. That can be the folder of the
		// analyzed solution, whose settings must not affect this server.
		HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(settings: null);

		_ = builder.Logging.AddConsole(static options => options.LogToStandardErrorThreshold = LogLevel.Trace);

		// The tools are registered as an object because the SDK would otherwise create another one for every call. The container
		// doesn't dispose what it didn't create, so this method does, after the server has stopped.
		using SolutionHost solutionHost = new(solutionPath);

		_ = builder.Services
			.AddMcpServer(static options => options.ServerInstructions = SolutionTools.ServerInstructions)
			.WithStdioServerTransport()
			.WithTools(new SolutionTools(solutionHost), SolutionTools.SerializerOptions);

		using IHost host = builder.Build();
		await host.RunAsync();

		return 0;
	}
}
