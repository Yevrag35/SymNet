using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using SymNet.Analysis;

namespace SymNet.Benchmarks;

/// <summary>
/// Measures what it costs to load a solution and to load it again, and whether anything from the previous loads stays in
/// memory.
/// </summary>
internal static class ReloadBenchmark
{
	private const int RELOADS = 4;

	/// <summary>
	/// Loads a solution several times, the way a server does.
	/// </summary>
	/// <param name="solutionPath">The path of the solution file.</param>
	/// <returns>The task that completes when the results have been written.</returns>
	public static async Task RunAsync(string solutionPath)
	{
		using SolutionHost host = new(Path.GetFullPath(solutionPath));
		await MeasureAsync("First load", static host => host.QueryAsync<EmptyQuery, int>(default, CancellationToken.None), host);
		_ = await host.QueryAsync<AnalyzersQuery, int>(default, CancellationToken.None);
		for (int i = 1; i <= RELOADS; i++)
		{
			await MeasureAsync($"Reload {i}  ", static host => host.ReloadAsync(CancellationToken.None), host);
		}

		Console.WriteLine($"Peak working set: {Process.GetCurrentProcess().PeakWorkingSet64 >> 20} MB");
	}

	/// <summary>
	/// Writes which analyzers the projects use, and how much of them is loaded.
	/// </summary>
	/// <param name="loaded">The solution.</param>
	/// <returns>The number of different analyzers.</returns>
	private static int DescribeAnalyzers(LoadedSolution loaded)
	{
		Dictionary<string, AnalyzerReference> analyzers = [];
		foreach (Project project in loaded.Solution.Projects)
		{
			foreach (AnalyzerReference analyzer in project.AnalyzerReferences)
			{
				_ = analyzers.TryAdd(analyzer.FullPath ?? analyzer.Display, analyzer);
			}
		}

		Console.WriteLine(
			$"{loaded.Solution.ProjectIds.Count} projects, {loaded.Problems.Count} problems, {analyzers.Count} analyzer assemblies, "
				+ $"{analyzers.Values.Count(static analyzer => !analyzer.GetGenerators(LanguageNames.CSharp).IsEmpty)} with source generators");

		return analyzers.Count;
	}

	/// <summary>
	/// Counts the assemblies that were loaded for analyzers.
	/// </summary>
	/// <remarks>
	/// The list of contexts doesn't help, because the runtime removes one as soon as it is asked to unload it. Its assemblies
	/// stay in this list until they are really gone.
	/// </remarks>
	/// <returns>The description.</returns>
	private static string DescribeAssemblies()
	{
		int permanent = 0;
		int unloadable = 0;
		foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
		{
			if (assembly.IsCollectible)
			{
				unloadable++;
			}
			else if (AssemblyLoadContext.GetLoadContext(assembly) != AssemblyLoadContext.Default)
			{
				permanent++;
			}
		}

		return $"{permanent} permanent and {unloadable} unloadable analyzer assemblies";
	}

	/// <summary>
	/// Measures one load.
	/// </summary>
	/// <param name="name">The name of the load.</param>
	/// <param name="load">The function that loads the solution.</param>
	/// <param name="host">The host of the solution.</param>
	/// <returns>The task that completes when the results have been written.</returns>
	private static async Task MeasureAsync(string name, Func<SolutionHost, Task> load, SolutionHost host)
	{
		long allocated = GC.GetTotalAllocatedBytes(precise: true);
		long start = Stopwatch.GetTimestamp();
		await load(host);
		double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
		allocated = GC.GetTotalAllocatedBytes(precise: true) - allocated;

		// What a server would still have at this point, and what nothing can release anymore.
		string before = DescribeAssemblies();

		// Without this, the method that replaced the solution is still on the stack, and can keep the previous one in memory.
		await Task.Yield();
		for (int i = 0; i < 3; i++)
		{
			GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
			GC.WaitForPendingFinalizers();
		}

		Console.WriteLine(
			$"{name}: {seconds:F2} s, {allocated >> 20} MB allocated, {before}. After a collection: {DescribeAssemblies()}, "
				+ $"{GC.GetTotalMemory(forceFullCollection: true) >> 20} MB managed");
	}

	/// <summary>
	/// Represents a query that writes which analyzers the projects use.
	/// </summary>
	private readonly record struct AnalyzersQuery : ISolutionQuery<int>
	{
		/// <inheritdoc/>
		public Task<int> RunAsync(LoadedSolution loaded, CancellationToken cancellationToken)
		{
			return Task.FromResult(DescribeAnalyzers(loaded));
		}
	}

	/// <summary>
	/// Represents a query that only needs the solution to be loaded.
	/// </summary>
	private readonly record struct EmptyQuery : ISolutionQuery<int>
	{
		/// <inheritdoc/>
		public Task<int> RunAsync(LoadedSolution loaded, CancellationToken cancellationToken)
		{
			return Task.FromResult(0);
		}
	}
}
