using Microsoft.CodeAnalysis;
using SymNet.Analysis;

namespace SymNet.Benchmarks;

/// <summary>
/// Measures what it costs to find out whether the files of a solution have changed, apart from what queries cost anyway.
/// </summary>
internal static class FreshnessBenchmark
{
	private const int CHECKS = 300;
	private const int QUERIES = 1000;

	/// <summary>
	/// Loads a solution, and measures checks and queries.
	/// </summary>
	/// <param name="solutionPath">The path of the solution file.</param>
	/// <param name="changedFile">
	/// The path of a source file to change, or <see langword="null"/> to leave the solution as it is and only measure what
	/// needs no change.
	/// </param>
	/// <returns>The task that completes when the results have been written.</returns>
	public static async Task RunAsync(string solutionPath, string? changedFile)
	{
		ManualTime time = new();
		using SolutionHost host = new(Path.GetFullPath(solutionPath), time);
		Stopwatch clock = Stopwatch.StartNew();
		Console.WriteLine($"Problems: {await host.QueryAsync(static loaded => Task.FromResult(loaded.Problems.Count), CancellationToken.None)}");
		Console.WriteLine($"Loaded in {clock.Elapsed.TotalSeconds:F2} s.");

		await host.QueryAsync(
			static async loaded =>
			{
				await MeasureChecksAsync(loaded);

				return 0;
			},
			CancellationToken.None);

		// Any name does. This one has no match, so that little else than the search itself is measured.
		await MeasureQueriesAsync("without the host", static (_, loaded) => FindAsync(loaded), host);
		await MeasureQueriesAsync("check skipped", static (host, _) => host.QueryAsync(FindAsync, CancellationToken.None), host);
		await MeasureQueriesAsync(
			"check needed",
			(host, _) =>
			{
				time.Advance(SolutionHost.MaxDetectionDelay);

				return host.QueryAsync(FindAsync, CancellationToken.None);
			},
			host);
		if (changedFile is null)
		{
			return;
		}

		await File.AppendAllTextAsync(changedFile, "// Changed.\n");
		time.Advance(SolutionHost.MaxDetectionDelay);
		clock.Restart();
		TypeSearchResult first = await host.QueryAsync(FindAsync, CancellationToken.None);
		Console.WriteLine($"First query after a change: {clock.Elapsed.TotalMilliseconds:F2} ms, {first.Freshness}");
		await MeasureQueriesAsync(
			"known to be stale",
			(host, _) =>
			{
				time.Advance(SolutionHost.MaxDetectionDelay);

				return host.QueryAsync(FindAsync, CancellationToken.None);
			},
			host);
	}

	/// <summary>
	/// Runs the query that all measurements use.
	/// </summary>
	/// <param name="loaded">The solution to search.</param>
	/// <returns>The result.</returns>
	private static Task<TypeSearchResult> FindAsync(LoadedSolution loaded)
	{
		return SolutionQueries.FindTypesAsync(loaded, "NoTypeHasThisName", exactOnly: true, maxResults: 50, CancellationToken.None);
	}

	/// <summary>
	/// Measures remembering the state of the files, and checking them while nothing changes.
	/// </summary>
	/// <param name="loaded">The solution.</param>
	/// <returns>The task that completes when the results have been written.</returns>
	private static async Task MeasureChecksAsync(LoadedSolution loaded)
	{
		Solution solution = loaded.Solution;
		List<double> times = [];

		// All of them stay in memory, so that the difference is what each one needs.
		SnapshotFiles[] all = new SnapshotFiles[20];
		long retained = GC.GetTotalMemory(forceFullCollection: true);
		for (int i = 0; i < all.Length; i++)
		{
			long start = Stopwatch.GetTimestamp();
			all[i] = new SnapshotFiles(solution, solution, loaded.FullPath, [], DateTime.UtcNow);
			times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
		}

		retained = (GC.GetTotalMemory(forceFullCollection: true) - retained) / all.Length;
		GC.KeepAlive(all);
		SnapshotFiles files = all[0];
		Console.WriteLine($"Remembering {files.Count.Files} files and {files.Count.Folders} folders: {Describe(times)}, {retained >> 10} KB retained");

		times.Clear();
		long allocated = 0;
		for (int i = 0; i < CHECKS; i++)
		{
			long before = GC.GetAllocatedBytesForCurrentThread();
			long start = Stopwatch.GetTimestamp();
			Task check = files.CheckAsync(findAll: false, CancellationToken.None);
			times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
			allocated = GC.GetAllocatedBytesForCurrentThread() - before;
			await check;
		}

		Console.WriteLine($"Checking them: {Describe(times)}, {allocated} B allocated, result {files.Freshness?.ToString() ?? "no change"}");
	}

	/// <summary>
	/// Measures a way to run the query.
	/// </summary>
	/// <param name="name">The name of the way.</param>
	/// <param name="query">The function that runs the query.</param>
	/// <param name="host">The host of the solution.</param>
	/// <returns>The task that completes when the results have been written.</returns>
	private static async Task MeasureQueriesAsync(
		string name,
		Func<SolutionHost, LoadedSolution, Task<TypeSearchResult>> query,
		SolutionHost host)
	{
		LoadedSolution loaded = await host.QueryAsync(static loaded => Task.FromResult(loaded), CancellationToken.None);

		// The runtime replaces code that runs often with a faster version, but only after a while.
		long warmUp = Stopwatch.GetTimestamp();
		while (Stopwatch.GetElapsedTime(warmUp) < TimeSpan.FromSeconds(1))
		{
			_ = await query(host, loaded);
		}

		List<double> times = new(QUERIES);
		long allocated = GC.GetTotalAllocatedBytes(precise: true);
		for (int i = 0; i < QUERIES; i++)
		{
			long start = Stopwatch.GetTimestamp();
			_ = await query(host, loaded);
			times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
		}

		allocated = GC.GetTotalAllocatedBytes(precise: true) - allocated;
		Console.WriteLine($"Query, {name}: {Describe(times)}, {allocated / QUERIES / 1024.0:F1} KB allocated");
	}

	/// <summary>
	/// Describes a list of times.
	/// </summary>
	/// <param name="times">The times in milliseconds, which are sorted afterwards.</param>
	/// <returns>The description.</returns>
	private static string Describe(List<double> times)
	{
		times.Sort();

		return $"median {times[times.Count / 2]:F3} ms, 95% {times[(int)(times.Count * 0.95)]:F3} ms";
	}

	/// <summary>
	/// Represents a clock that only moves when the benchmark says so, which decides whether a query needs a check.
	/// </summary>
	private sealed class ManualTime : TimeProvider
	{
		private long _ticks;

		/// <inheritdoc/>
		public override long TimestampFrequency => TimeSpan.TicksPerSecond;

		/// <summary>
		/// Moves the clock.
		/// </summary>
		/// <param name="time">How far to move it.</param>
		public void Advance(TimeSpan time)
		{
			_ticks += time.Ticks;
		}

		/// <inheritdoc/>
		public override long GetTimestamp()
		{
			return _ticks;
		}
	}
}
