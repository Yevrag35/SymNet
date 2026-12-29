using SymNet.Analysis;

namespace SymNet.Tests;

public sealed class LoadedSolutionTests
{
	private readonly SampleSolutionFixture _sample;

	public LoadedSolutionTests(SampleSolutionFixture sample)
	{
		_sample = sample;
	}

	[Fact]
	public void Overview_lists_each_target_framework_as_its_own_project()
	{
		SolutionOverview overview = SolutionQueries.GetOverview(_sample.Loaded);

		Assert.Equal(
			[
				new ProjectIdentity("Legacy/Shapes.csproj", "net10.0"),
				new ProjectIdentity("Rendering/Rendering.csproj", "net11.0"),
				new ProjectIdentity("Shapes/Shapes.csproj", "net10.0"),
				new ProjectIdentity("Shapes/Shapes.csproj", "net11.0"),
			],
			overview.Projects.Select(static project => project.Id));
		Assert.Empty(overview.LoadProblems);
	}

	[Fact]
	public void Overview_resolves_a_project_reference_to_one_target_framework()
	{
		SolutionOverview overview = SolutionQueries.GetOverview(_sample.Loaded);

		ProjectSummary rendering = Assert.Single(overview.Projects, static project => project.AssemblyName == "Rendering");
		Assert.Equal([new ProjectIdentity("Shapes/Shapes.csproj", "net11.0")], rendering.ProjectReferences);
	}

	[Fact]
	public async Task Load_reports_projects_that_are_missing_or_have_unresolved_types()
	{
		using LoadedSolution loaded = await LoadedSolution.LoadAsync(
			FixtureSolutions.Incomplete,
			TestContext.Current.CancellationToken);

		Assert.Contains(loaded.Problems, static problem =>
			problem.Kind == "Failure" && problem.Message.Contains("Missing.csproj"));
		Assert.Contains(loaded.Problems, static problem =>
			problem.Kind == "CompileErrors" && problem.Message.Contains("Broken/Broken.csproj") && problem.Message.Contains("CS0246"));
	}

	[Fact]
	public async Task Load_throws_when_the_solution_file_does_not_exist()
	{
		AnalysisException exception = await Assert.ThrowsAsync<AnalysisException>(static () =>
			LoadedSolution.LoadAsync("DoesNotExist.slnx", TestContext.Current.CancellationToken));

		Assert.Contains("DoesNotExist.slnx", exception.Message);
	}

	[Fact]
	public async Task Dispose_makes_the_snapshot_unavailable()
	{
		LoadedSolution loaded = await LoadedSolution.LoadAsync(
			FixtureSolutions.Incomplete,
			TestContext.Current.CancellationToken);

		loaded.Dispose();

		Assert.Throws<ObjectDisposedException>(() => loaded.Solution);
	}
}
