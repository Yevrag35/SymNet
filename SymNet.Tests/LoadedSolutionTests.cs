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
	public async Task Load_keeps_a_harmless_Roslyn_warning_without_calling_results_incomplete()
	{
		await FixtureSolutions.RestoreAsync(FixtureSolutions.RepeatedFile, TestContext.Current.CancellationToken);
		using LoadedSolution loaded = await LoadedSolution.LoadAsync(
			FixtureSolutions.RepeatedFile,
			TestContext.Current.CancellationToken);

		TypeSearchResult types = await FindWidgetsAsync(loaded);

		Assert.Empty(loaded.Problems);
		Assert.Equal(0, types.LoadProblemCount);

		LoadWarning warning = Assert.Single(loaded.Warnings);
		Assert.Null(warning.Code);
		Assert.Equal("Repeated/Repeated.csproj", warning.Project);
		Assert.Contains("Notes.txt", warning.Message);
	}

	[Fact]
	public async Task Load_tells_problems_apart_from_harmless_warnings()
	{
		await FixtureSolutions.RestoreAsync(FixtureSolutions.Warning, TestContext.Current.CancellationToken);
		using LoadedSolution loaded = await LoadedSolution.LoadAsync(
			FixtureSolutions.Warning,
			TestContext.Current.CancellationToken);

		SolutionOverview overview = SolutionQueries.GetOverview(loaded);
		TypeSearchResult types = await FindWidgetsAsync(loaded);

		Assert.Equal(3, overview.LoadProblems.Count);
		Assert.Equal(3, types.LoadProblemCount);

		LoadProblem failure = Assert.Single(overview.LoadProblems, static problem => problem.Kind == "Failure");
		Assert.Contains("Failing.csproj", failure.Message);
		Assert.Contains("The source couldn't be generated.", failure.Message);

		// Roslyn says nothing at all about source files that don't exist.
		LoadProblem missing = Assert.Single(overview.LoadProblems, static problem => problem.Kind == "MissingSource");
		Assert.Contains("LostSource/LostSource.csproj (net11.0) lists 2 source file(s)", missing.Message);
		Assert.Contains("'LostSource/Missing.cs'", missing.Message);

		// Roslyn only warns about the lost reference, but the method body that needs it doesn't compile.
		LoadProblem errors = Assert.Single(overview.LoadProblems, static problem => problem.Kind == "CompileErrors");
		Assert.Contains("LostReference/LostReference.csproj", errors.Message);
		Assert.Contains("CS0103", errors.Message);

		// The noisy project targets two frameworks, and both give the warning.
		Assert.Equal(2, overview.LoadWarnings.Count);
		Assert.Contains(
			new LoadWarning("FIXTURE001", "Noisy/Noisy.csproj", "This warning doesn't affect the source."),
			overview.LoadWarnings);
		Assert.Contains(overview.LoadWarnings, static warning =>
			warning.Project == "LostReference/LostReference.csproj" && warning.Message.Contains("Lost.dll"));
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

	private static Task<TypeSearchResult> FindWidgetsAsync(LoadedSolution loaded)
	{
		return SolutionQueries.FindTypesAsync(loaded, "Widget", maxResults: 50, TestContext.Current.CancellationToken);
	}
}
