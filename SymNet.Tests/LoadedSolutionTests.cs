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
		Assert.Empty(overview.LoadWarnings);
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
	public async Task Load_counts_an_MSBuild_error_as_a_problem_but_not_an_MSBuild_warning()
	{
		await FixtureSolutions.RestoreAsync(FixtureSolutions.Warning, TestContext.Current.CancellationToken);
		using LoadedSolution loaded = await LoadedSolution.LoadAsync(
			FixtureSolutions.Warning,
			TestContext.Current.CancellationToken);

		SolutionOverview overview = SolutionQueries.GetOverview(loaded);
		TypeSearchResult types = await SolutionQueries.FindTypesAsync(
			loaded,
			"Widget",
			maxResults: 50,
			TestContext.Current.CancellationToken);

		LoadProblem problem = Assert.Single(overview.LoadProblems);
		Assert.Equal("Failure", problem.Kind);
		Assert.Contains("Failing.csproj", problem.Message);
		Assert.Contains("The source couldn't be generated.", problem.Message);
		Assert.Equal(1, types.LoadProblemCount);

		// The project targets two frameworks, and both give the warning.
		Assert.Equal(
			[new LoadWarning("FIXTURE001", "Noisy/Noisy.csproj", "This warning doesn't affect the source.")],
			overview.LoadWarnings);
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
