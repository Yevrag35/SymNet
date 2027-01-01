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
	public async Task A_failed_reload_does_not_leave_outdated_results_behind()
	{
		string solutionPath = await FixtureSolutions.CopySampleAsync("FailedReload", CancellationToken);
		using SolutionHost host = new(solutionPath);
		LoadedSolution first = await GetLoadedAsync(host);
		string content = await File.ReadAllTextAsync(solutionPath, CancellationToken);

		await File.WriteAllTextAsync(solutionPath, "<Solution><Unclosed", CancellationToken);

		_ = await Assert.ThrowsAsync<AnalysisException>(() => host.ReloadAsync(CancellationToken));
		Assert.Throws<ObjectDisposedException>(() => first.Solution);
		_ = await Assert.ThrowsAsync<AnalysisException>(() => GetLoadedAsync(host));

		await File.WriteAllTextAsync(solutionPath, content, CancellationToken);
		Assert.Equal(4, (await GetLoadedAsync(host)).Solution.ProjectIds.Count);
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

	// Queries must not keep the solution that they receive. These tests do, to see what happens to it afterwards.
	private static Task<LoadedSolution> GetLoadedAsync(SolutionHost host)
	{
		return host.QueryAsync(static loaded => Task.FromResult(loaded), CancellationToken);
	}
}
