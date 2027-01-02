using System.Runtime;
using System.Text.Json;
using SymNet.Analysis;
using SymNet.Mcp;

namespace SymNet.Benchmarks;

/// <summary>
/// Measures how long questions about documentation take, how much memory they allocate, and how long the answers are.
/// </summary>
/// <remarks>
/// <para>
/// The first question about a type or a member includes what the compiler does to create the XML of its comment. The compiler keeps
/// that, so a repeated question shows what SymNet itself costs, and what a cache could save.
/// </para>
/// <para>
/// Every question has a token that can be canceled, like those that the MCP SDK makes.
/// </para>
/// </remarks>
internal static class DocumentationBenchmark
{
	private const int COMPILED_WHEN_WARM = 50;
	private const int ROUNDS = 11;
	private const int SLOWEST = 5;

	/// <summary>
	/// Loads a solution, and asks for the documentation of its types and members.
	/// </summary>
	/// <param name="solutionPath">The path of the solution file.</param>
	/// <param name="worstCases">The types and members to measure one by one, before those that are chosen at random.</param>
	/// <returns>The task that completes when the results have been written.</returns>
	public static async Task RunAsync(string solutionPath, SymbolIdentity[] worstCases)
	{
		using CancellationTokenSource source = new();
		Stopwatch clock = Stopwatch.StartNew();
		using LoadedSolution loaded = await LoadedSolution.LoadAsync(solutionPath, CancellationToken.None);
		Console.WriteLine(
			$"Loaded in {clock.Elapsed.TotalSeconds:F1} s, with {loaded.Problems.Count} problems. {Program.GetMemory()}");

		// The answers are gone when a method returns, so the memory after it is what the questions leave behind.
		if (worstCases.Length > 0)
		{
			await RunWorstCasesAsync(loaded, worstCases, source.Token);
			Console.WriteLine(Program.GetMemory());
		}

		SymbolIdentity[] symbols = await Program.ChooseSymbolsAsync(loaded);
		Console.WriteLine($"Chose {symbols.Length} types and members. {Program.GetMemory()}");
		await RunSessionAsync(loaded, symbols, source.Token);
		Console.WriteLine(Program.GetMemory());
	}

	/// <summary>
	/// Asks one question, and measures its time and allocations.
	/// </summary>
	/// <param name="loaded">The solution.</param>
	/// <param name="symbolId">The identity of the type or the member.</param>
	/// <param name="cancellationToken">The token of the question.</param>
	/// <returns>What the question cost, including the allocations of every thread in that time, and its answer.</returns>
	private static async Task<(Cost Cost, DocumentationResult Result)> AskAsync(
		LoadedSolution loaded,
		SymbolIdentity symbolId,
		CancellationToken cancellationToken)
	{
		long allocated = GC.GetTotalAllocatedBytes(precise: true);
		long start = Stopwatch.GetTimestamp();
		DocumentationResult result = await SolutionQueries.GetDocumentationAsync(
			loaded,
			symbolId,
			includeXml: false,
			cancellationToken);

		double milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

		return (new Cost(milliseconds, (GC.GetTotalAllocatedBytes(precise: true) - allocated) / 1024.0), result);
	}

	/// <summary>
	/// Describes what an answer has.
	/// </summary>
	/// <param name="result">The answer.</param>
	/// <returns>The description.</returns>
	private static string Describe(DocumentationResult result)
	{
		string description = IsInherited(result) ? "inherited"
			: IsDocumented(result) ? "documented"
			: "undocumented";

		return result.Problems is null ? description : $"{description}, with a problem";
	}

	/// <summary>
	/// Determines whether an answer has any documentation.
	/// </summary>
	/// <param name="result">The answer.</param>
	/// <returns>
	/// <see langword="true"/> if it does, wherever that comes from; otherwise, <see langword="false"/>, also if there is only
	/// documentation that interfaces disagree about.
	/// </returns>
	private static bool IsDocumented(DocumentationResult result)
	{
		return (result.Documentation ?? result.ExtensionBlock) is not null;
	}

	/// <summary>
	/// Determines whether any documentation in an answer was written for another type or member.
	/// </summary>
	/// <param name="result">The answer.</param>
	/// <returns><see langword="true"/> if any was; otherwise, <see langword="false"/>.</returns>
	private static bool IsInherited(DocumentationResult result)
	{
		return result.InheritedFrom?.Any(static source => source.Elements is not null) == true;
	}

	/// <summary>
	/// Asks about each type and member once, and then again after the runtime has optimized the code that answers.
	/// </summary>
	/// <param name="loaded">The solution.</param>
	/// <param name="symbols">The identities of the types and members.</param>
	/// <param name="cancellationToken">The token of the questions.</param>
	/// <returns>The results in the same order.</returns>
	private static async Task<Measurement[]> MeasureAsync(
		LoadedSolution loaded,
		SymbolIdentity[] symbols,
		CancellationToken cancellationToken)
	{
		Cost[] first = new Cost[symbols.Length];
		for (int i = 0; i < symbols.Length; i++)
		{
			(first[i], _) = await AskAsync(loaded, symbols[i], cancellationToken);
		}

		// The runtime replaces code that runs often with a faster version. Roslyn has so much of it that this takes several seconds,
		// and the times don't change for most of them, so only the number of compiled methods shows when it is over.
		long compiled;
		do
		{
			compiled = JitInfo.GetCompiledMethodCount();
			long start = Stopwatch.GetTimestamp();
			do
			{
				foreach (SymbolIdentity symbol in symbols)
				{
					_ = await SolutionQueries.GetDocumentationAsync(loaded, symbol, includeXml: false, cancellationToken);
				}
			}
			while (Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(1));
		}
		while (JitInfo.GetCompiledMethodCount() - compiled > COMPILED_WHEN_WARM);

		double[][] times = [.. symbols.Select(static _ => new double[ROUNDS])];
		for (int round = 0; round < ROUNDS; round++)
		{
			for (int i = 0; i < symbols.Length; i++)
			{
				long start = Stopwatch.GetTimestamp();
				_ = await SolutionQueries.GetDocumentationAsync(loaded, symbols[i], includeXml: false, cancellationToken);
				times[i][round] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
			}
		}

		// Counting every allocated byte stops all threads, so the allocations have a round of their own, whose times don't count.
		Measurement[] measurements = new Measurement[symbols.Length];
		for (int i = 0; i < symbols.Length; i++)
		{
			(Cost again, DocumentationResult result) = await AskAsync(loaded, symbols[i], cancellationToken);
			Array.Sort(times[i]);
			measurements[i] = new Measurement(symbols[i], first[i], again with { Milliseconds = times[i][ROUNDS / 2] }, result);
		}

		return measurements;
	}

	/// <summary>
	/// Asks about many different types and members, one after another.
	/// </summary>
	/// <param name="loaded">The solution.</param>
	/// <param name="symbols">The identities of the types and members.</param>
	/// <param name="cancellationToken">The token of the questions.</param>
	/// <returns>The task that completes when the results have been written.</returns>
	private static async Task RunSessionAsync(LoadedSolution loaded, SymbolIdentity[] symbols, CancellationToken cancellationToken)
	{
		Measurement[] measurements = await MeasureAsync(loaded, symbols, cancellationToken);
		DocumentationResult[] results = [.. measurements.Select(static measurement => measurement.Result)];
		Console.WriteLine($"  Documented {results.Count(IsDocumented)}, of which inherited {results.Count(IsInherited)}");
		Console.WriteLine($"  With interfaces that disagree {results.Count(static result => result.ConflictingDocumentation is not null)}");
		Console.WriteLine($"  With a problem {results.Count(static result => result.Problems is not null)}");
		WriteCosts("First question", measurements.Select(static measurement => measurement.First));
		WriteCosts("Repeated", measurements.Select(static measurement => measurement.Again));
		Console.WriteLine($"  Characters in an answer: {Program.GetSizes(results)}");
		Console.WriteLine("Slowest first questions:");
		foreach (Measurement measurement in measurements
			.OrderByDescending(static measurement => measurement.First.Milliseconds)
			.Take(SLOWEST))
		{
			Write(measurement);
		}

		Console.WriteLine("Slowest repeated questions:");
		foreach (Measurement measurement in measurements
			.OrderByDescending(static measurement => measurement.Again.Milliseconds)
			.Take(SLOWEST))
		{
			Write(measurement);
		}
	}

	/// <summary>
	/// Asks about the types and members whose documentation is the most work.
	/// </summary>
	/// <param name="loaded">The solution.</param>
	/// <param name="symbols">The identities of the types and members.</param>
	/// <param name="cancellationToken">The token of the questions.</param>
	/// <returns>The task that completes when the results have been written.</returns>
	private static async Task RunWorstCasesAsync(LoadedSolution loaded, SymbolIdentity[] symbols, CancellationToken cancellationToken)
	{
		Console.WriteLine("Worst cases:");
		foreach (Measurement measurement in await MeasureAsync(loaded, symbols, cancellationToken))
		{
			Write(measurement);
			foreach (string problem in measurement.Result.Problems ?? [])
			{
				Console.WriteLine($"    {problem}");
			}
		}
	}

	/// <summary>
	/// Writes what was measured for one type or member.
	/// </summary>
	/// <param name="measurement">The results.</param>
	private static void Write(Measurement measurement)
	{
		(SymbolIdentity symbol, Cost first, Cost again, DocumentationResult result) = measurement;
		int characters = JsonSerializer.Serialize(result, SolutionTools.SerializerOptions).Length;
		Console.WriteLine(
			$"  {first.Milliseconds,8:F2} ms {first.Kilobytes,7:F0} KB, again {again.Milliseconds,8:F3} ms {again.Kilobytes,7:F0} KB, "
				+ $"{characters,6} characters  {symbol.DocumentationId} ({Describe(result)})");
	}

	/// <summary>
	/// Writes how the costs of all questions are distributed.
	/// </summary>
	/// <param name="name">The name of the questions.</param>
	/// <param name="costs">The costs, of which there is at least one.</param>
	private static void WriteCosts(string name, IEnumerable<Cost> costs)
	{
		Cost[] all = [.. costs];
		double[] times = [.. all.Select(static cost => cost.Milliseconds).Order()];
		double[] allocated = [.. all.Select(static cost => cost.Kilobytes).Order()];
		Console.WriteLine($"  {name}");
		Console.WriteLine($"    Time       median {times[times.Length / 2]:F3} ms, 95% {times[(int)(times.Length * 0.95)]:F3} ms, "
			+ $"slowest {times[^1]:F3} ms, total {times.Sum():F1} ms");
		Console.WriteLine($"    Allocated  median {allocated[allocated.Length / 2]:F1} KB, "
			+ $"95% {allocated[(int)(allocated.Length * 0.95)]:F1} KB, most {allocated[^1]:F1} KB, total {allocated.Sum() / 1024:F1} MB");
	}

	/// <summary>
	/// Represents what a question costs.
	/// </summary>
	/// <param name="Milliseconds">The time in milliseconds.</param>
	/// <param name="Kilobytes">What was allocated, in units of 1,024 bytes.</param>
	private readonly record struct Cost(double Milliseconds, double Kilobytes);

	/// <summary>
	/// Represents what was measured for one type or member.
	/// </summary>
	/// <param name="Symbol">The identity of the type or the member.</param>
	/// <param name="First">What the first question cost.</param>
	/// <param name="Again">What a repeated question costs, with the median of its times.</param>
	/// <param name="Result">The answer.</param>
	private sealed record Measurement(SymbolIdentity Symbol, Cost First, Cost Again, DocumentationResult Result);
}
