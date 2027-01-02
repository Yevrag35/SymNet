using SymNet.Analysis;

namespace SymNet.Tests;

public sealed class SolutionHostTests
{
	private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Queries_share_one_loaded_solution()
	{
		using SolutionHost host = new(FixtureSolutions.Incomplete);

		LoadedSolution first = await GetLoadedAsync(host);
		LoadedSolution second = await GetLoadedAsync(host);

		Assert.Same(first, second);
	}

	[Fact]
	public async Task Reload_replaces_and_disposes_the_loaded_solution()
	{
		using SolutionHost host = new(FixtureSolutions.Incomplete);
		LoadedSolution first = await GetLoadedAsync(host);

		await host.ReloadAsync(CancellationToken);
		LoadedSolution second = await GetLoadedAsync(host);

		Assert.NotSame(first, second);
		Assert.Throws<ObjectDisposedException>(() => first.Solution);
		Assert.NotNull(second.Solution);
	}

	[Fact]
	public async Task Reload_waits_for_a_running_query_before_disposing_its_solution()
	{
		using SolutionHost host = new(FixtureSolutions.Incomplete);
		TaskCompletionSource<LoadedSolution> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource finish = new(TaskCreationOptions.RunContinuationsAsynchronously);

		Task<int> query = host.QueryAsync(
			async loaded =>
			{
				started.SetResult(loaded);
				await finish.Task;

				return loaded.Solution.ProjectIds.Count;
			},
			CancellationToken);
		LoadedSolution inUse = await started.Task;
		Task reload = host.ReloadAsync(CancellationToken);

		Assert.False(reload.IsCompleted);
		Assert.NotNull(inUse.Solution);

		finish.SetResult();
		Assert.Equal(1, await query);
		await reload;
		Assert.Throws<ObjectDisposedException>(() => inUse.Solution);
	}

	[Fact]
	public async Task Reload_shows_changes_to_the_source_that_queries_do_not_see_before_it()
	{
		string solutionPath = await FixtureSolutions.CopySampleAsync("Reload", CancellationToken);
		using SolutionHost host = new(solutionPath);
		Assert.Equal(0, await CountTypesAsync(host, "Triangle"));

		await File.WriteAllTextAsync(
			Path.Combine(Path.GetDirectoryName(solutionPath)!, "Legacy", "Triangle.cs"),
			"namespace Shapes; public sealed class Triangle;",
			CancellationToken);

		Assert.Equal(0, await CountTypesAsync(host, "Triangle"));
		await host.ReloadAsync(CancellationToken);
		Assert.Equal(1, await CountTypesAsync(host, "Triangle"));
	}

	[Fact]
	public async Task A_reload_that_does_not_finish_keeps_the_previous_solution()
	{
		string solutionPath = await FixtureSolutions.CopySampleAsync("FailedReload", CancellationToken);
		using SolutionHost host = new(solutionPath);
		LoadedSolution first = await GetLoadedAsync(host);
		string content = await File.ReadAllTextAsync(solutionPath, CancellationToken);

		await File.WriteAllTextAsync(solutionPath, "<Solution><Unclosed", CancellationToken);

		AnalysisException failed = await Assert.ThrowsAsync<AnalysisException>(() => host.ReloadAsync(CancellationToken));
		Assert.Contains("couldn't be loaded", failed.Message);
		Assert.Contains("loaded before is still in use", failed.Message);
		Assert.Same(first, await GetLoadedAsync(host));
		Assert.Equal(4, first.Solution.ProjectIds.Count);

		// The answers say that they can be outdated, because the solution file is different.
		Assert.Equal(Freshness.Stale, await GetFreshnessAsync(host));

		await File.WriteAllTextAsync(solutionPath, content, CancellationToken);
		using CancellationTokenSource source = new();
		Task canceled = host.ReloadAsync(source.Token);
		Task<LoadedSolution> waiting = GetLoadedAsync(host);
		Assert.False(waiting.IsCompleted);
		await source.CancelAsync();
		_ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);
		Assert.Same(first, await waiting);

		await host.ReloadAsync(CancellationToken);
		LoadedSolution second = await GetLoadedAsync(host);
		Assert.NotSame(first, second);
		Assert.Null(second.Freshness);
		Assert.Throws<ObjectDisposedException>(() => first.Solution);
	}

	[Fact]
	public async Task Staleness_lasts_until_a_reload_succeeds_and_never_changes_results()
	{
		string solutionPath = await FixtureSolutions.CopyAsync(FixtureSolutions.Changing, "Staleness", CancellationToken);
		string folder = Path.GetDirectoryName(solutionPath)!;
		string engine = Path.Combine(folder, "Core", "Engine.cs");
		string content = await File.ReadAllTextAsync(engine, CancellationToken);
		string solution = await File.ReadAllTextAsync(solutionPath, CancellationToken);
		ManualTime time = new();
		using SolutionHost host = new(solutionPath, time);

		TypeSearchResult before = await FindEnginesAsync();
		Assert.Null(before.Freshness);
		Assert.Equal(2, before.TotalMatches);
		Assert.Null((await host.GetOverviewAsync(CancellationToken)).FileChanges);

		// The type has another name now, but queries still see the one that was loaded.
		await File.WriteAllTextAsync(engine, content.Replace("class Engine", "class Motor"), CancellationToken);
		time.Advance(SolutionHost.MaxDetectionDelay);
		TypeSearchResult stale = await FindEnginesAsync();
		Assert.Equal(Freshness.Stale, stale.Freshness);
		Assert.Equal(before.Types.Select(static type => type.Id), stale.Types.Select(static type => type.Id));

		// A question about something that is only in the new source fails, and says why.
		AnalysisException missing = await Assert.ThrowsAsync<AnalysisException>(() => host.QueryAsync(
			loaded => SolutionQueries.GetTypeMembersAsync(
				loaded,
				new SymbolIdentity(new ProjectIdentity("Core/Core.csproj", "net11.0"), "T:Core.Motor"),
				CancellationToken),
			CancellationToken));
		Assert.Contains("doesn't declare a type with the ID 'T:Core.Motor'", missing.Message);
		Assert.Contains("Files have changed since the solution was loaded", missing.Message);

		// Undoing the change doesn't help, and the overview still adds what changes later.
		await File.WriteAllTextAsync(engine, content, CancellationToken);
		await File.AppendAllTextAsync(Path.Combine(folder, "App", "Screen.cs"), "\n", CancellationToken);
		time.Advance(SolutionHost.MaxDetectionDelay);
		Assert.Equal(Freshness.Stale, (await FindEnginesAsync()).Freshness);
		Assert.Equal(
			["App/Screen.cs", "Core/Engine.cs"],
			(await host.GetOverviewAsync(CancellationToken)).FileChanges!.Changes.Select(static change => change.File));

		// A reload that fails changes nothing, so the answers still don't look up to date.
		await File.WriteAllTextAsync(solutionPath, "<Solution><Unclosed", CancellationToken);
		_ = await Assert.ThrowsAsync<AnalysisException>(() => host.ReloadAsync(CancellationToken));
		TypeSearchResult kept = await FindEnginesAsync();
		Assert.Equal(Freshness.Stale, kept.Freshness);
		Assert.Equal(before.Types.Select(static type => type.Id), kept.Types.Select(static type => type.Id));

		await File.WriteAllTextAsync(engine, content.Replace("class Engine", "class Motor"), CancellationToken);
		await File.WriteAllTextAsync(solutionPath, solution, CancellationToken);
		await host.ReloadAsync(CancellationToken);
		TypeSearchResult after = await FindEnginesAsync();
		Assert.Null(after.Freshness);
		Assert.Equal(0, after.TotalMatches);

		// What was known about the previous solution is gone, and the new one is checked against its own files.
		Assert.Null((await host.GetOverviewAsync(CancellationToken)).FileChanges);
		await File.WriteAllTextAsync(engine, content, CancellationToken);
		time.Advance(SolutionHost.MaxDetectionDelay);
		Assert.Equal(Freshness.Stale, (await FindEnginesAsync()).Freshness);

		Task<TypeSearchResult> FindEnginesAsync()
		{
			return host.QueryAsync(
				static loaded => SolutionQueries.FindTypesAsync(loaded, "Engine", exactOnly: true, 50, CancellationToken),
				CancellationToken);
		}
	}

	[Fact]
	public async Task Queries_share_a_check_unless_they_were_requested_long_enough_after_it_started()
	{
		string solutionPath = await FixtureSolutions.CopyAsync(FixtureSolutions.Changing, "SharedCheck", CancellationToken);
		string engine = Path.Combine(Path.GetDirectoryName(solutionPath)!, "Core", "Engine.cs");
		ManualTime time = new();
		using SolutionHost host = new(solutionPath, time);
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource finish = new(TaskCreationOptions.RunContinuationsAsynchronously);

		// The first query checks the files, and keeps the others waiting while one of the files changes.
		Task<Freshness?> first = host.QueryAsync(
			async loaded =>
			{
				started.SetResult();
				await finish.Task;

				return loaded.Freshness;
			},
			CancellationToken);
		await started.Task;
		Task<Freshness?>[] together = [.. Enumerable.Range(0, 8).Select(_ => GetFreshnessAsync(host))];
		await File.AppendAllTextAsync(engine, "\n", CancellationToken);
		time.Advance(SolutionHost.MaxDetectionDelay - TimeSpan.FromTicks(1));
		Task<Freshness?> soon = GetFreshnessAsync(host);
		time.Advance(TimeSpan.FromHours(1));
		finish.SetResult();

		// They only ran an hour later, but were requested before the longest delay was over.
		Assert.Null(await first);
		Assert.All(await Task.WhenAll(together), static freshness => Assert.Null(freshness));
		Assert.Null(await soon);

		// Exactly at the limit, a query has to know about the change.
		await host.ReloadAsync(CancellationToken);
		Assert.Null(await GetFreshnessAsync(host));
		await File.AppendAllTextAsync(engine, "\n", CancellationToken);
		time.Advance(SolutionHost.MaxDetectionDelay);
		Assert.Equal(Freshness.Stale, await GetFreshnessAsync(host));

		// A check of the previous solution says nothing about the new one, however recent it is.
		await host.ReloadAsync(CancellationToken);
		await File.AppendAllTextAsync(engine, "\n", CancellationToken);
		Assert.Equal(Freshness.Stale, await GetFreshnessAsync(host));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task A_query_that_fails_gives_the_reason_and_lets_the_next_one_run(bool failsLater)
	{
		string solutionPath = await FixtureSolutions.CopyAsync(
			FixtureSolutions.Changing,
			failsLater ? "FailsLater" : "FailsAtOnce",
			CancellationToken);
		ManualTime time = new();
		using SolutionHost host = new(solutionPath, time);
		AnalysisException expected = new("There is no such thing.");
		InvalidOperationException unexpected = new();

		// While nothing has changed, every exception arrives as it was thrown, and never before there is a task.
		Assert.Same(expected, await Assert.ThrowsAsync<AnalysisException>(() => FailAsync(expected)));
		Assert.Same(unexpected, await Assert.ThrowsAsync<InvalidOperationException>(() => FailAsync(unexpected)));

		await File.AppendAllTextAsync(
			Path.Combine(Path.GetDirectoryName(solutionPath)!, "Core", "Engine.cs"),
			"\n",
			CancellationToken);
		time.Advance(SolutionHost.MaxDetectionDelay);
		AnalysisException stale = await Assert.ThrowsAsync<AnalysisException>(() => FailAsync(expected));
		Assert.StartsWith("There is no such thing. Files have changed since the solution was loaded", stale.Message);
		Assert.Same(expected, stale.InnerException);
		Assert.Same(unexpected, await Assert.ThrowsAsync<InvalidOperationException>(() => FailAsync(unexpected)));

		// A query that is canceled while it runs isn't one that failed.
		Task canceled = FailAsync(new OperationCanceledException());
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => canceled);
		Assert.True(canceled.IsCanceled);
		Assert.Equal(Freshness.Stale, await GetFreshnessAsync(host));

		Task<int> FailAsync(Exception exception)
		{
			return host.QueryAsync<int>(
				loaded => failsLater ? FailLaterAsync(exception) : throw exception,
				CancellationToken);
		}

		static async Task<int> FailLaterAsync(Exception exception)
		{
			await Task.Yield();

			throw exception;
		}
	}

	[Fact]
	public async Task A_canceled_query_that_is_still_waiting_never_runs_and_never_lets_another_one_in()
	{
		using SolutionHost host = new(FixtureSolutions.Incomplete);
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
		Task<int> running = host.QueryAsync(
			async _ =>
			{
				started.SetResult();
				await finish.Task;

				return 1;
			},
			CancellationToken);
		await started.Task;
		using CancellationTokenSource source = new();
		bool hasRun = false;
		Task<int> canceled = host.QueryAsync(
			_ =>
			{
				hasRun = true;

				return Task.FromResult(2);
			},
			source.Token);
		Task<LoadedSolution> waiting = GetLoadedAsync(host);

		await source.CancelAsync();
		_ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);

		Assert.True(canceled.IsCanceled);
		Assert.False(waiting.IsCompleted);
		finish.SetResult();
		Assert.Equal(1, await running);
		Assert.NotNull(await waiting);
		Assert.False(hasRun);
	}

	[Fact]
	public async Task The_first_query_already_knows_what_changed_while_the_solution_was_loading()
	{
		string solutionPath = await FixtureSolutions.CopyAsync(FixtureSolutions.Changing, "ChangingLoad", CancellationToken);
		string folder = Path.GetDirectoryName(solutionPath)!;

		// Loading a project runs this target, which is after MSBuild read the files and before Roslyn reads the source.
		await File.WriteAllTextAsync(
			Path.Combine(folder, "Directory.Build.targets"),
			"""
			<Project>
				<Target Name="ChangeFiles" BeforeTargets="CoreCompile" Condition="'$(MSBuildProjectName)' == 'App'">
					<Touch Files="$(MSBuildThisFileDirectory)App.props" />
					<WriteLinesToFile File="Late.cs" Lines="class Late;" />
					<WriteLinesToFile File="Screen.cs" Lines="class Replaced;" Overwrite="true" />
				</Target>
			</Project>
			""",
			CancellationToken);
		using SolutionHost host = new(solutionPath, new ManualTime());

		// The snapshot has the new source, so that file isn't outdated.
		Assert.Equal(1, await CountTypesAsync(host, "Replaced"));
		Assert.Equal(0, await CountTypesAsync(host, "Late"));
		SolutionOverview overview = await host.GetOverviewAsync(CancellationToken);
		Assert.Equal(Freshness.PossiblyStale, overview.Freshness);
		Assert.Equal(
			[
				new FileChange("App.props", FileChangeKind.Modified, IsPossible: true),
				new FileChange("App/Late.cs", FileChangeKind.Added, IsPossible: true),
			],
			overview.FileChanges!.Changes);
	}

	[Fact]
	public async Task Freshness_is_independent_of_load_problems()
	{
		using SolutionHost host = new(FixtureSolutions.Incomplete);

		SolutionOverview overview = await host.GetOverviewAsync(CancellationToken);

		Assert.NotEmpty(overview.LoadProblems);
		Assert.Null(overview.Freshness);
		Assert.Null(overview.FileChanges);
	}

	[Fact]
	public async Task Disposing_the_host_disposes_the_loaded_solution()
	{
		SolutionHost host = new(FixtureSolutions.Incomplete);
		LoadedSolution loaded = await GetLoadedAsync(host);

		host.Dispose();

		Assert.Throws<ObjectDisposedException>(() => loaded.Solution);
	}

	private static Task<int> CountTypesAsync(SolutionHost host, string name)
	{
		return host.QueryAsync(
			async loaded => (await SolutionQueries.FindTypesAsync(loaded, name, exactOnly: false, 50, CancellationToken)).TotalMatches,
			CancellationToken);
	}

	private static Task<Freshness?> GetFreshnessAsync(SolutionHost host)
	{
		return host.QueryAsync(static loaded => Task.FromResult(loaded.Freshness), CancellationToken);
	}

	// Queries must not keep the solution that they receive. These tests do, to see what happens to it afterwards.
	private static Task<LoadedSolution> GetLoadedAsync(SolutionHost host)
	{
		return host.QueryAsync(static loaded => Task.FromResult(loaded), CancellationToken);
	}
}
