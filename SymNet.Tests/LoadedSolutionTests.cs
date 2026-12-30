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
	public async Task Load_reports_a_source_file_that_exists_but_can_not_be_read()
	{
		string solutionPath = await FixtureSolutions.CopySampleAsync("UnreadSource", TestContext.Current.CancellationToken);
		string shapes = Path.Combine(Path.GetDirectoryName(solutionPath)!, "Shapes");
		string held = Path.Combine(shapes, "Held.cs");
		await File.WriteAllTextAsync(held, "namespace Shapes; public class Held;", TestContext.Current.CancellationToken);

		// These have an empty syntax tree too, but nothing is wrong with them.
		await File.WriteAllBytesAsync(Path.Combine(shapes, "Empty.cs"), [], TestContext.Current.CancellationToken);
		await File.WriteAllBytesAsync(Path.Combine(shapes, "OnlyMark.cs"), [0xEF, 0xBB, 0xBF], TestContext.Current.CancellationToken);

		using FileStream handle = new(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
		using LoadedSolution loaded = await LoadedSolution.LoadAsync(solutionPath, TestContext.Current.CancellationToken);
		TypeSearchResult types = await SolutionQueries.FindTypesAsync(
			loaded,
			"Held",
			maxResults: 50,
			TestContext.Current.CancellationToken);

		// Nothing uses the type, so there is no compile error to give it away either.
		Assert.Equal(0, types.TotalMatches);
		Assert.Equal(2, types.LoadProblemCount);
		Assert.All(loaded.Problems, static problem =>
		{
			Assert.Equal("MissingSource", problem.Kind);
			Assert.Contains("lists 1 source file(s)", problem.Message);
			Assert.Contains("'Shapes/Held.cs'", problem.Message);
			Assert.Contains("being used by another process", problem.Message);
		});
	}

	[Theory]
	[InlineData(RoslynChange.LostMember, "get_LostMember")]
	[InlineData(RoslynChange.LostType, "Microsoft.CodeAnalysis.LostType")]
	[InlineData(RoslynChange.StructType, "ValueTypes are not supported")]
	public async Task Load_says_when_Roslyn_no_longer_tells_which_files_it_could_not_read(RoslynChange change, string cause)
	{
		await FixtureSolutions.RestoreAsync(FixtureSolutions.Warning, TestContext.Current.CancellationToken);
		using LoadedSolution loaded = await LoadedSolution.LoadAsync(
			FixtureSolutions.Warning,
			BrokenRoslyn.Create(change),
			TestContext.Current.CancellationToken);

		LoadProblem unverified = Assert.Single(loaded.Problems, static problem => problem.Kind == "UnverifiedSource");
		Assert.Contains("can't check whether every source file was read", unverified.Message);
		Assert.Contains("2 source file(s) look empty", unverified.Message);
		Assert.Contains("'LostSource/Missing.cs'", unverified.Message);
		Assert.Contains("isn't compatible with the version of Roslyn", unverified.Message);
		Assert.Contains(cause, unverified.Message);

		// Everything that doesn't need the lost part of Roslyn works as before.
		Assert.Equal(["CompileErrors", "Failure", "UnverifiedSource"], loaded.Problems.Select(static problem => problem.Kind).Order());
		TypeSearchResult types = await FindWidgetsAsync(loaded);
		Assert.NotEqual(0, types.TotalMatches);
		Assert.Equal(3, types.LoadProblemCount);
	}

	[Fact]
	public async Task Load_says_that_it_can_not_check_source_files_even_when_none_looks_empty()
	{
		using LoadedSolution loaded = await LoadedSolution.LoadAsync(
			FixtureSolutions.Sample,
			BrokenRoslyn.Create(RoslynChange.LostMember),
			TestContext.Current.CancellationToken);

		LoadProblem unverified = Assert.Single(loaded.Problems);
		Assert.Equal("UnverifiedSource", unverified.Kind);
		Assert.Contains("No source file looks empty", unverified.Message);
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
