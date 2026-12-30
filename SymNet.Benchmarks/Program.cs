using Microsoft.CodeAnalysis;
using SymNet.Analysis;

namespace SymNet.Benchmarks;

/// <summary>
/// Measures how long reference searches take, and how much memory they hold on to.
/// </summary>
/// <remarks>
/// Every run is a process of its own, because a search is faster when an earlier one already looked at the same code.
/// Run it once with <c>--unresolved</c> and once without to compare the two.
/// </remarks>
internal static class Program
{
	private const string USAGE = """
		Usage: SymNet.Benchmarks <stress | solution file> [--unresolved]

		  stress           Generates a solution that is much worse than real code, and searches it.
		  solution file    Searches for 500 different types and members, chosen at random but always the same ones.
		  --unresolved     Also looks for uses of the names that the compiler can't resolve.
		""";
	private const int SEARCHES = 500;

	/// <summary>
	/// Runs the benchmark that the arguments ask for.
	/// </summary>
	/// <param name="args">The command-line arguments.</param>
	/// <returns>The exit code, which is zero if the benchmark ran.</returns>
	private static async Task<int> Main(string[] args)
	{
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
	/// Chooses the types and members to search for in a solution.
	/// </summary>
	/// <param name="loaded">The solution.</param>
	/// <returns>The IDs, which are the same every time as long as the solution doesn't change.</returns>
	private static async Task<(TypeIdentity TypeId, string? MemberId)[]> ChooseSymbolsAsync(LoadedSolution loaded)
	{
		List<(TypeIdentity TypeId, string? MemberId)> all = [];
		foreach (Project project in loaded.Solution.Projects)
		{
			Compilation? compilation = await project.GetCompilationAsync();
			foreach (INamedTypeSymbol type in (compilation?.GetSymbolsWithName(static _ => true, SymbolFilter.Type) ?? [])
				.OfType<INamedTypeSymbol>()
				.Where(static type => type.GetDocumentationCommentId() is not null && !IsFileLocal(type)))
			{
				TypeIdentity id = new(loaded.GetIdentity(project), type.GetDocumentationCommentId()!);
				TypeMembersResult members = await SolutionQueries.GetTypeMembersAsync(loaded, id, CancellationToken.None);
				all.Add((id, null));
				all.AddRange(members.Members.Select(member => (id, member.DocumentationId)));
			}
		}

		Random random = new(Seed: 4242);

		return [.. all
			.OrderBy(static symbol => $"{symbol.TypeId} {symbol.MemberId}", StringComparer.Ordinal)
			.OrderBy(_ => random.Next())
			.Take(SEARCHES)];
	}

	/// <summary>
	/// Describes the memory in use after everything that isn't needed anymore is gone.
	/// </summary>
	/// <returns>The description.</returns>
	private static string GetMemory()
	{
		GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
		GC.WaitForPendingFinalizers();

		return $"Memory: {GC.GetTotalMemory(forceFullCollection: true) >> 20} MB.";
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
		(TypeIdentity TypeId, string? MemberId)[] symbols = await ChooseSymbolsAsync(loaded);
		List<(double Milliseconds, ReferencesResult Result)> searches = [];
		foreach ((TypeIdentity typeId, string? memberId) in symbols)
		{
			searches.Add(await SearchAsync(loaded, typeId, memberId, includeUnresolved));
		}

		double[] later = [.. searches.Skip(1).Select(static search => search.Milliseconds).Order()];
		Console.WriteLine($"{searches.Count} searches found {searches.Sum(static search => search.Result.TotalReferences)} references.");
		Console.WriteLine($"  First     {searches[0].Milliseconds,7:F0} ms");
		Console.WriteLine($"  Median    {later[later.Length / 2],7:F0} ms");
		Console.WriteLine($"  95%       {later[(int)(later.Length * 0.95)],7:F0} ms");
		Console.WriteLine($"  Slowest   {later[^1],7:F0} ms");
		Console.WriteLine($"  Total     {searches.Sum(static search => search.Milliseconds),7:F0} ms");
		Console.WriteLine($"  Most related members: {searches.Max(static search => search.Result.RelatedMembers.Count)}");
		Console.WriteLine($"  Unresolved uses: {searches.Sum(static search => search.Result.TotalUnresolved ?? 0)}");
		Console.WriteLine(GetMemory());
		Console.WriteLine("Slowest searches:");
		foreach ((double milliseconds, ReferencesResult result) in searches.OrderByDescending(static search => search.Milliseconds).Take(8))
		{
			Console.WriteLine($"  {milliseconds,7:F0} ms {result.TotalReferences,6} references  {result.Symbol.Name}");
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
		ProjectIdentity library = new("Library/Library.csproj", "net11.0");
		foreach ((string typeId, string memberId) in StressSolution.Searches)
		{
			TypeIdentity id = new(library, typeId);
			(double first, ReferencesResult result) = await SearchAsync(loaded, id, memberId, includeUnresolved);
			(double again, _) = await SearchAsync(loaded, id, memberId, includeUnresolved);
			Console.WriteLine(
				$"  {first,7:F0} ms, again {again,6:F0} ms, {result.TotalReferences,6} references  {result.Symbol.Name,-26} {GetMemory()}");
		}
	}

	/// <summary>
	/// Runs and times one search.
	/// </summary>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="typeId">The identity of the type.</param>
	/// <param name="memberId">The ID of the member, or <see langword="null"/> for the type itself.</param>
	/// <param name="includeUnresolved">Whether to include unresolved uses.</param>
	/// <returns>The time that the search took, and its result.</returns>
	private static async Task<(double Milliseconds, ReferencesResult Result)> SearchAsync(
		LoadedSolution loaded,
		TypeIdentity typeId,
		string? memberId,
		bool includeUnresolved)
	{
		Stopwatch clock = Stopwatch.StartNew();
		ReferencesResult result = await SolutionQueries.FindReferencesAsync(
			loaded,
			typeId,
			memberId,
			maxResults: 50,
			includeUnresolved,
			CancellationToken.None);

		return (clock.Elapsed.TotalMilliseconds, result);
	}
}
