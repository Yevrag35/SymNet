using SymNet.Analysis;
using SymNet.Mcp;

namespace SymNet.Benchmarks;

/// <summary>
/// Measures what a call costs on its way from a tool to the query and back, apart from what the query costs.
/// </summary>
/// <remarks>
/// <para>
/// The solution has no projects, so that Roslyn has nothing to do, and its files are only checked once. What an asynchronous
/// method allocates depends on whether it has to wait, and for what. Each scenario is one of these cases, and fails if the calls
/// don't run that way.
/// </para>
/// <para>
/// Every call has a token that can be canceled, like those that the MCP SDK makes. The calls share one, so the results don't
/// include what a token allocates when something waits for its cancellation for the first time.
/// </para>
/// </remarks>
internal static class OrchestrationBenchmark
{
	private const int CALLS = 10_000;
	private const int ROUNDS = 51;

	private static readonly Task<object> s_finished = Task.FromResult(new object());

	/// <summary>
	/// Runs one scenario, or all of them.
	/// </summary>
	/// <param name="scenario">
	/// The name of the scenario, or <see langword="null"/> to run them one after the other in this process.
	/// </param>
	/// <returns>The task that completes when the results have been written.</returns>
	public static async Task RunAsync(string? scenario)
	{
		using SolutionHost host = new(CreateEmptySolution(), new ManualTime());
		using CancellationTokenSource source = new();
		CancellationToken cancellationToken = source.Token;
		LoadedSolution loaded = await host.QueryAsync<LoadedQuery, LoadedSolution>(default, cancellationToken);
		SolutionTools tools = new(host);

		// The same search with and without everything around it. The difference includes what the tool itself adds to the host.
		Func<Task> tool = () => tools.FindTypesAsync("Name", cancellationToken, exactOnly: true);
		Cost search = Measure(() => RunSynchronous(
			() => SolutionQueries.FindTypesAsync(loaded, "Name", exactOnly: true, maxResults: 50, cancellationToken)));
		Func<Task> query = () => host.QueryAsync<AnswerQuery, object>(new(s_finished), cancellationToken);

		Console.WriteLine("For each call, without the query itself:");
		if (scenario is null or "synchronous")
		{
			Console.WriteLine("Synchronous completion, where the gate is free and the query has its answer at once");
			Write("Host", Measure(() => RunSynchronous(query)));
			Write("find_types", Measure(() => RunSynchronous(tool)) - search);
		}

		if (scenario is null or "suspended")
		{
			// No search has to wait in a solution without projects, so this one has no tool.
			Console.WriteLine("Suspension, where the gate is free and the query finishes later");
			Write("Host", Measure(() => RunSuspended(host, cancellationToken)));
		}

		if (scenario is null or "contended")
		{
			Console.WriteLine("Gate contention, where another query is running and the query has its answer at once after that");
			Write("Host", Measure(() => RunContended(host, query)));
			Write("find_types", Measure(() => RunContended(host, tool)) - search);
		}
	}

	/// <summary>
	/// Writes a solution without projects to the output folder.
	/// </summary>
	/// <returns>The path of the solution file.</returns>
	private static string CreateEmptySolution()
	{
		string directory = Path.Combine(AppContext.BaseDirectory, "EmptySolution");
		string solution = Path.Combine(directory, "Empty.slnx");
		_ = Directory.CreateDirectory(directory);
		File.WriteAllText(solution, "<Solution />");

		return solution;
	}

	/// <summary>
	/// Repeats a round of calls, first until the runtime has optimized the code, and then to measure it.
	/// </summary>
	/// <param name="round">The function that runs the calls, and returns what all of them cost together.</param>
	/// <returns>The medians for one call.</returns>
	private static Cost Measure(Func<Cost> round)
	{
		long warmUp = Stopwatch.GetTimestamp();
		while (Stopwatch.GetElapsedTime(warmUp) < TimeSpan.FromSeconds(1.5))
		{
			_ = round();
		}

		double[] bytes = new double[ROUNDS];
		double[] nanoseconds = new double[ROUNDS];
		for (int i = 0; i < ROUNDS; i++)
		{
			(bytes[i], nanoseconds[i]) = round();
		}

		Array.Sort(bytes);
		Array.Sort(nanoseconds);

		return new Cost(bytes[ROUNDS / 2] / CALLS, nanoseconds[ROUNDS / 2] / CALLS);
	}

	/// <summary>
	/// Throws an exception if the calls don't run the way that a scenario says.
	/// </summary>
	/// <param name="condition">Whether they do.</param>
	/// <exception cref="InvalidOperationException">Thrown when <paramref name="condition"/> is false.</exception>
	private static void Require(bool condition)
	{
		if (!condition)
		{
			throw new InvalidOperationException("The calls don't run the way that the scenario says, so the results would be wrong.");
		}
	}

	/// <summary>
	/// Starts calls while another query is running, and then lets that one finish.
	/// </summary>
	/// <param name="host">The host that the calls wait for.</param>
	/// <param name="call">The function that makes one call.</param>
	/// <returns>What the calls cost together, including the objects that wait for the gate.</returns>
	private static Cost RunContended(SolutionHost host, Func<Task> call)
	{
		Task[] calls = new Task[CALLS];
		TaskCompletionSource<object> answer = new();
		Task<object> running = host.QueryAsync<AnswerQuery, object>(new(answer.Task), CancellationToken.None);
		Require(!running.IsCompleted);

		Cost start = Cost.Now();
		for (int i = 0; i < calls.Length; i++)
		{
			calls[i] = call();
		}

		foreach (Task task in calls)
		{
			Require(!task.IsCompleted);
		}

		// The last call gets its turn last, so this hardly ever has to wait for more than one.
		answer.SetResult(calls);
		for (int i = calls.Length - 1; i >= 0; i--)
		{
			calls[i].GetAwaiter().GetResult();
		}

		return Cost.Now() - start;
	}

	/// <summary>
	/// Makes calls whose query only finishes after the host has started to wait for it.
	/// </summary>
	/// <param name="host">The host to call.</param>
	/// <param name="cancellationToken">The token of the calls.</param>
	/// <returns>What the calls cost together, without the tasks that they wait for.</returns>
	private static Cost RunSuspended(SolutionHost host, CancellationToken cancellationToken)
	{
		TaskCompletionSource<object>[] answers = new TaskCompletionSource<object>[CALLS];
		for (int i = 0; i < answers.Length; i++)
		{
			answers[i] = new TaskCompletionSource<object>();
		}

		Cost start = Cost.Now();
		foreach (TaskCompletionSource<object> answer in answers)
		{
			Task<object> call = host.QueryAsync<AnswerQuery, object>(new(answer.Task), cancellationToken);
			Require(!call.IsCompleted);

			// This also runs the rest of the call, on this thread.
			answer.SetResult(answers);
			Require(call.IsCompletedSuccessfully);
		}

		return Cost.Now() - start;
	}

	/// <summary>
	/// Makes calls that never have to wait.
	/// </summary>
	/// <param name="call">The function that makes one call.</param>
	/// <returns>What the calls cost together.</returns>
	private static Cost RunSynchronous(Func<Task> call)
	{
		Cost start = Cost.Now();
		for (int i = 0; i < CALLS; i++)
		{
			Require(call().IsCompletedSuccessfully);
		}

		return Cost.Now() - start;
	}

	/// <summary>
	/// Writes what a call costs.
	/// </summary>
	/// <param name="name">The name of what was called.</param>
	/// <param name="cost">The cost.</param>
	private static void Write(string name, Cost cost)
	{
		Console.WriteLine($"  {name,-12}{cost.Bytes,7:F0} B {cost.Nanoseconds,7:F0} ns");
	}

	/// <summary>
	/// Represents a query that returns a task that it is given, so that it costs nothing and finishes when the benchmark says so.
	/// </summary>
	/// <param name="Answer">The task.</param>
	private readonly record struct AnswerQuery(Task<object> Answer) : ISolutionQuery<object>
	{
		/// <inheritdoc/>
		public Task<object> RunAsync(LoadedSolution loaded, CancellationToken cancellationToken)
		{
			return this.Answer;
		}
	}

	/// <summary>
	/// Represents what was allocated in a period, by every thread, and how long it took.
	/// </summary>
	/// <param name="Bytes">The number of bytes.</param>
	/// <param name="Nanoseconds">The time in nanoseconds.</param>
	private readonly record struct Cost(double Bytes, double Nanoseconds)
	{
		/// <summary>
		/// Subtracts the start of a period from its end, or a part from a whole.
		/// </summary>
		/// <param name="left">The end or the whole.</param>
		/// <param name="right">The start or the part.</param>
		/// <returns>The difference.</returns>
		public static Cost operator -(Cost left, Cost right)
		{
			return new Cost(left.Bytes - right.Bytes, left.Nanoseconds - right.Nanoseconds);
		}

		/// <summary>
		/// Gets the totals of the process up to now.
		/// </summary>
		/// <returns>The totals.</returns>
		public static Cost Now()
		{
			return new Cost(
				GC.GetTotalAllocatedBytes(precise: true),
				Stopwatch.GetElapsedTime(0).TotalNanoseconds);
		}
	}
}
