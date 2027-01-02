using System.Text.Json;
using Microsoft.CodeAnalysis;
using SymNet.Analysis;
using SymNet.Benchmarks.Serialization;
using SymNet.Mcp;

namespace SymNet.Benchmarks;

/// <summary>
/// Measures how long reference searches take, how much memory they allocate and hold on to, and how long the answers are.
/// It also measures questions about documentation in the same way, how long it takes to find out whether files have changed, and to
/// convert the answers to JSON, and what calls cost apart from their queries.
/// </summary>
/// <remarks>
/// Every run is a process of its own, because a search is faster when an earlier one already looked at the same code.
/// Run it once with <c>--unresolved</c> and once without to compare the two.
/// </remarks>
internal static class Program
{
	private const string USAGE = """
		Usage: SymNet.Benchmarks <stress | solution file> [--unresolved]
		       SymNet.Benchmarks documentation <stress | solution file>
		       SymNet.Benchmarks freshness <stress | solution file>
		       SymNet.Benchmarks reload <stress | solution file>
		       SymNet.Benchmarks orchestration [synchronous | suspended | contended]
		       SymNet.Benchmarks serialization [check | loop <strategy> | BenchmarkDotNet arguments]

		  stress           Generates a solution that is much worse than real code, and searches it.
		  solution file    Searches for 500 different types and members, chosen at random but always the same ones.
		  --unresolved     Also looks for uses of the names that the compiler can't resolve.
		  documentation    Asks for the documentation of 500 different types and members, for each of them once and then again. In
		                   the generated solution, it first asks about those whose documentation is the most work.
		  freshness        Measures checks for changed files, and queries with and without one. It only changes a file, to measure
		                   that too, in the generated solution.
		  reload           Measures the first load and the ones after it, and what stays in memory from one to the next.
		  orchestration    Measures what a call costs on its way from a tool to the query and back, without a query to speak of.
		                   The calls never wait, wait for their query, or wait for another one. Without the name of one of these
		                   scenarios, it runs all of them in one process.
		  serialization    Measures ways to convert enum values in answers to JSON, without loading a solution. With check, it
		                   compares their output instead. With loop, it only runs one of them for a while.
		""";
	private const int SEARCHES = 500;

	/// <summary>
	/// Runs the benchmark that the arguments ask for.
	/// </summary>
	/// <param name="args">The command-line arguments.</param>
	/// <returns>The exit code, which is zero if the benchmark ran.</returns>
	private static async Task<int> Main(string[] args)
	{
		if (args is ["serialization", .. string[] rest])
		{
			return SerializationProgram.Run(rest);
		}

		if (args is ["documentation", string documented])
		{
			await (documented == "stress"
				? DocumentationBenchmark.RunAsync(StressSolution.Create(), StressSolution.Documented)
				: DocumentationBenchmark.RunAsync(documented, worstCases: []));

			return 0;
		}

		if (args is ["freshness", string solution])
		{
			string path = solution == "stress" ? StressSolution.Create() : solution;
			await FreshnessBenchmark.RunAsync(
				path,
				solution == "stress" ? Path.Combine(Path.GetDirectoryName(path)!, "App", "C0.cs") : null);

			return 0;
		}

		if (args is ["reload", string reloaded])
		{
			await ReloadBenchmark.RunAsync(reloaded == "stress" ? StressSolution.Create() : reloaded);

			return 0;
		}

		if (args is ["orchestration"] or ["orchestration", "synchronous" or "suspended" or "contended"])
		{
			await OrchestrationBenchmark.RunAsync(args is [_, string scenario] ? scenario : null);

			return 0;
		}

		bool includeUnresolved = args.Contains("--unresolved");
		if (args.Except(["--unresolved"]).ToArray() is not [string target])
		{
			Console.Error.WriteLine(USAGE);

			return 1;
		}

		bool isStress = target == "stress";
		Stopwatch clock = Stopwatch.StartNew();
		using LoadedSolution loaded = await LoadedSolution.LoadAsync(
			isStress ? StressSolution.Create() : target,
			CancellationToken.None);
		Console.WriteLine($"Loaded in {clock.Elapsed.TotalSeconds:F1} s, with {loaded.Problems.Count} problems. {GetMemory()}");
		Console.WriteLine($"Unresolved uses: {(includeUnresolved ? "included" : "not included")}");

		if (isStress)
		{
			await RunStressAsync(loaded, includeUnresolved);
		}
		else
		{
			await RunSessionAsync(loaded, includeUnresolved);
		}

		return 0;
	}

	/// <summary>
	/// Chooses the types and members of a solution to ask about.
	/// </summary>
	/// <param name="loaded">The solution.</param>
	/// <returns>The IDs, which are the same every time as long as the solution doesn't change.</returns>
	internal static async Task<SymbolIdentity[]> ChooseSymbolsAsync(LoadedSolution loaded)
	{
		List<SymbolIdentity> all = [];
		foreach (Project project in loaded.Solution.Projects)
		{
			Compilation? compilation = await project.GetCompilationAsync();
			foreach (INamedTypeSymbol type in (compilation?.GetSymbolsWithName(static _ => true, SymbolFilter.Type) ?? [])
				.OfType<INamedTypeSymbol>()
				.Where(static type => type.GetDocumentationCommentId() is not null && !IsFileLocal(type)))
			{
				SymbolIdentity id = new(loaded.GetIdentity(project), type.GetDocumentationCommentId()!);
				TypeMembersResult members = await SolutionQueries.GetTypeMembersAsync(loaded, id, CancellationToken.None);
				all.Add(id);
				all.AddRange(members.Members
					.Select(static member => member.DocumentationId)
					.OfType<string>()
					.Select(memberId => id with { DocumentationId = memberId }));
			}
		}

		Random random = new(Seed: 4242);

		return [.. all
			.OrderBy(static symbol => symbol.ToString(), StringComparer.Ordinal)
			.OrderBy(_ => random.Next())
			.Take(SEARCHES)];
	}

	/// <summary>
	/// Describes the memory in use after everything that isn't needed anymore is gone.
	/// </summary>
	/// <returns>The description.</returns>
	internal static string GetMemory()
	{
		GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
		GC.WaitForPendingFinalizers();

		return $"Memory: {GC.GetTotalMemory(forceFullCollection: true) >> 20} MB.";
	}

	/// <summary>
	/// Describes how long answers are when the server sends them to a client.
	/// </summary>
	/// <typeparam name="T">The type of the answers.</typeparam>
	/// <param name="results">The answers.</param>
	/// <returns>The description.</returns>
	internal static string GetSizes<T>(IEnumerable<T> results)
	{
		int[] sizes = [.. results
			.Select(static result => JsonSerializer.Serialize(result, SolutionTools.SerializerOptions).Length)
			.Order()];

		return $"median {sizes[sizes.Length / 2]}, 95% {sizes[(int)(sizes.Length * 0.95)]}, longest {sizes[^1]}";
	}

	/// <summary>
	/// Determines whether a type needs its source file to be identified.
	/// </summary>
	/// <param name="type">The type.</param>
	/// <returns>
	/// <see langword="true"/> if the type or a type around it is only visible in its own file; otherwise,
	/// <see langword="false"/>.
	/// </returns>
	private static bool IsFileLocal(INamedTypeSymbol type)
	{
		return type.IsFileLocal || (type.ContainingType is not null && IsFileLocal(type.ContainingType));
	}

	/// <summary>
	/// Searches for many different types and members, one after another, the way an agent does.
	/// </summary>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="includeUnresolved">Whether to include unresolved uses.</param>
	/// <returns>The task that completes when the results have been written.</returns>
	private static async Task RunSessionAsync(LoadedSolution loaded, bool includeUnresolved)
	{
		List<(double Milliseconds, double Kilobytes, ReferencesResult Result)> searches = [];
		foreach (SymbolIdentity symbolId in await ChooseSymbolsAsync(loaded))
		{
			searches.Add(await SearchAsync(loaded, symbolId, includeUnresolved));
		}

		double[] later = [.. searches.Skip(1).Select(static search => search.Milliseconds).Order()];
		double[] allocated = [.. searches.Select(static search => search.Kilobytes).Order()];
		Console.WriteLine($"{searches.Count} searches found {searches.Sum(static search => search.Result.TotalReferences)} references.");
		Console.WriteLine($"  First     {searches[0].Milliseconds,7:F0} ms");
		Console.WriteLine($"  Median    {later[later.Length / 2],7:F0} ms");
		Console.WriteLine($"  95%       {later[(int)(later.Length * 0.95)],7:F0} ms");
		Console.WriteLine($"  Slowest   {later[^1],7:F0} ms");
		Console.WriteLine($"  Total     {searches.Sum(static search => search.Milliseconds),7:F0} ms");
		Console.WriteLine($"  Allocated {allocated.Sum() / 1024,7:F0} MB, median {allocated[allocated.Length / 2]:F0} KB, "
			+ $"95% {allocated[(int)(allocated.Length * 0.95)]:F0} KB");
		Console.WriteLine($"  Characters in an answer: {GetSizes(searches.Select(static search => search.Result))}");
		Console.WriteLine($"  Most related members: {searches.Max(static search =>
			search.Result.RelatedMembers?.Sum(static group => group.DocumentationIds.Count) ?? 0)}");
		Console.WriteLine($"  Unresolved uses: {searches.Sum(static search => search.Result.TotalUnresolved ?? 0)}");
		Console.WriteLine(GetMemory());
		Console.WriteLine("Slowest searches:");
		foreach ((double milliseconds, _, ReferencesResult result) in searches.OrderByDescending(static search => search.Milliseconds).Take(8))
		{
			Console.WriteLine($"  {milliseconds,7:F0} ms {result.TotalReferences,6} references  {result.Symbol.DocumentationId}");
		}
	}

	/// <summary>
	/// Searches the generated solution, and shows how memory grows from one search to the next.
	/// </summary>
	/// <param name="loaded">The generated solution.</param>
	/// <param name="includeUnresolved">Whether to include unresolved uses.</param>
	/// <returns>The task that completes when the results have been written.</returns>
	private static async Task RunStressAsync(LoadedSolution loaded, bool includeUnresolved)
	{
		foreach (string memberId in StressSolution.Searches)
		{
			SymbolIdentity id = new(StressSolution.Library, memberId);
			(double first, double firstSize, ReferencesResult result) = await SearchAsync(loaded, id, includeUnresolved);
			(double again, double againSize, _) = await SearchAsync(loaded, id, includeUnresolved);
			Console.WriteLine(
				$"  {first,7:F0} ms {firstSize / 1024,7:F1} MB, again {again,6:F0} ms {againSize / 1024,6:F1} MB, "
					+ $"{result.TotalReferences,6} references  {memberId,-26} {GetMemory()}");
		}
	}

	/// <summary>
	/// Runs one search, and measures its time and allocations.
	/// </summary>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="symbolId">The identity of the type or the member.</param>
	/// <param name="includeUnresolved">Whether to include unresolved uses.</param>
	/// <returns>The time that the search took, how much every thread allocated in that time, and its result.</returns>
	private static async Task<(double Milliseconds, double Kilobytes, ReferencesResult Result)> SearchAsync(
		LoadedSolution loaded,
		SymbolIdentity symbolId,
		bool includeUnresolved)
	{
		long allocated = GC.GetTotalAllocatedBytes(precise: true);
		Stopwatch clock = Stopwatch.StartNew();
		ReferencesResult result = await SolutionQueries.FindReferencesAsync(
			loaded,
			symbolId,
			maxResults: 50,
			includeUnresolved,
			CancellationToken.None);

		double milliseconds = clock.Elapsed.TotalMilliseconds;

		return (milliseconds, (GC.GetTotalAllocatedBytes(precise: true) - allocated) / 1024.0, result);
	}
}
