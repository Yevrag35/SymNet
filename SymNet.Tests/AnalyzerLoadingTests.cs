using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Tests how the source generators that a solution contains are loaded, and what a reload does with them.
/// </summary>
public sealed class AnalyzerLoadingTests
{
	private readonly SampleSolutionFixture _sample;

	public AnalyzerLoadingTests(SampleSolutionFixture sample)
	{
		_sample = sample;
	}

	private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Each_reload_uses_the_current_generator_and_the_current_assembly_that_it_depends_on()
	{
		RebuiltAssemblies assemblies = await RebuiltAssemblies.CreateAsync("Reloads");
		using SolutionHost host = new(assemblies.SolutionPath);
		Assert.Equal(["FirstDraft", "FirstPhrase"], await FindGeneratedTypesAsync(host));

		AssemblyName name = AssemblyName.GetAssemblyName(assemblies.Generator);
		assemblies.CompileGenerator("SecondDraft");
		Assert.Equal(name.FullName, AssemblyName.GetAssemblyName(assemblies.Generator).FullName);
		Assert.Equal(["Generators/bin/Debug/netstandard2.0/Generators.dll"], await FindChangedFilesAsync(host));
		await host.ReloadAsync(CancellationToken);
		Assert.Equal(["FirstPhrase", "SecondDraft"], await FindGeneratedTypesAsync(host));

		// The generator stays the same, and only what it depends on is different.
		assemblies.CompilePhrases("SecondPhrase");
		Assert.Equal(["Phrases/bin/Debug/netstandard2.0/Phrases.dll"], await FindChangedFilesAsync(host));
		await host.ReloadAsync(CancellationToken);
		Assert.Equal(["SecondDraft", "SecondPhrase"], await FindGeneratedTypesAsync(host));

		// Going back to an assembly that was loaded before works too.
		assemblies.CompileGenerator("FirstDraft");
		assemblies.CompilePhrases("ThirdPhrase");
		await host.ReloadAsync(CancellationToken);
		Assert.Equal(["FirstDraft", "ThirdPhrase"], await FindGeneratedTypesAsync(host));
	}

	[Fact]
	public async Task Reloads_and_loads_that_do_not_finish_leave_no_assemblies_behind()
	{
		RebuiltAssemblies assemblies = await RebuiltAssemblies.CreateAsync("Unloading");
		using SolutionHost host = new(assemblies.SolutionPath);
		_ = await FindGeneratedTypesAsync(host);
		WeakReference first = Assert.Single(FindContexts(assemblies));

		await host.ReloadAsync(CancellationToken);
		WeakReference second = Assert.Single(FindContexts(assemblies));
		await WaitUntilUnloadedAsync(first);
		Assert.True(second.IsAlive);

		// This is canceled when every source generator has already run.
		WeakReference? canceled = null;
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => LoadedSolution.LoadAsync(
			assemblies.SolutionPath,
			new RoslynInternals
			{
				ReadErrorAccessor = (_, _) =>
				{
					canceled = Assert.Single(FindContexts(assemblies), context => context.Target != second.Target);

					throw new OperationCanceledException();
				},
			},
			CancellationToken));
		await WaitUntilUnloadedAsync(canceled!);
		Assert.True(second.IsAlive);
	}

	[Fact]
	public async Task Each_folder_has_its_own_assemblies_but_all_share_those_of_the_compiler()
	{
		RebuiltAssemblies assemblies = await RebuiltAssemblies.CreateAsync("Folders");
		string others = Path.Combine(assemblies.Folder, "Others");

		// The SDK removes all but the newest of several analyzers with the same file name, unless they are added as late as this.
		await File.WriteAllTextAsync(
			Path.Combine(assemblies.Folder, "Directory.Build.targets"),
			"""
			<Project>
				<Target Name="AddOthers" BeforeTargets="CoreCompile" Condition="'$(MSBuildProjectName)' == 'App'">
					<ItemGroup>
						<Analyzer Include="$(MSBuildThisFileDirectory)Others/*.dll" />
					</ItemGroup>
				</Target>
			</Project>
			""",
			CancellationToken);

		// The generator outside this folder needs the exact version of the other one. The generator inside it gets its neighbor.
		assemblies.CompilePhrases("OtherPhrase", Path.Combine(others, "Phrases.dll"), "2.0.0.0");
		assemblies.CompileGenerator(
			static source => source
				.Replace("public class Catalog;\\n\\n", "")
				.Replace("public class FirstDraft : Catalog;\\n\\n", ""),
			Path.Combine(others, "OtherGenerators.dll"));
		string immutable = Assembly.Load("System.Collections.Immutable").Location;
		File.Copy(immutable, Path.Combine(others, Path.GetFileName(immutable)));
		using SolutionHost host = new(assemblies.SolutionPath);

		Assert.Equal(["FirstDraft", "FirstPhrase", "OtherPhrase"], await FindGeneratedTypesAsync(host));

		AssemblyLoadContext context = Assert.Single(AssemblyLoadContext.All, context => context.Name == others);
		Assert.Equal(
			["OtherGenerators", "Phrases"],
			context.Assemblies.Select(static assembly => assembly.GetName().Name).Order());

		// An assembly without a location was read from its file once, so there is neither a lock nor a copy of it.
		Assert.All(context.Assemblies, static assembly => Assert.Empty(assembly.Location));
	}

	[Fact]
	public async Task Load_says_why_a_source_generator_is_missing_from_the_results()
	{
		RebuiltAssemblies assemblies = await RebuiltAssemblies.CreateAsync("FailedAnalyzers");
		const string LOAD_FAILURE = "App/App.csproj (net11.0) uses 1 analyzer(s) that couldn't be loaded";

		await File.WriteAllTextAsync(assemblies.Generator, "This isn't an assembly.", CancellationToken);
		string invalid = await GetFailureAsync(assemblies);
		Assert.Contains(LOAD_FAILURE, invalid);
		Assert.Contains("'Generators/bin/Debug/netstandard2.0/Generators.dll'", invalid);

		assemblies.CompileGenerator(static source => source.Replace(
			"public void Initialize",
			"public NameGenerator() => throw new System.InvalidOperationException(\"It isn't ready.\");\n\n\tpublic void Initialize"));
		string throwing = await GetFailureAsync(assemblies);
		Assert.Contains(LOAD_FAILURE, throwing);
		Assert.EndsWith("Generators.NameGenerator: It isn't ready.", throwing);

		string newer = Path.Combine(assemblies.Folder, "Newer", "Microsoft.CodeAnalysis.dll");
		RebuiltAssemblies.Compile(
			newer,
			"""
			[assembly: System.Reflection.AssemblyVersion("99.0.0.0")]

			namespace Microsoft.CodeAnalysis;

			public sealed class GeneratorAttribute : System.Attribute;

			public interface IIncrementalGenerator;
			""");
		RebuiltAssemblies.Compile(
			assemblies.Generator,
			"[Microsoft.CodeAnalysis.Generator] public sealed class Newer : Microsoft.CodeAnalysis.IIncrementalGenerator;",
			MetadataReference.CreateFromFile(newer));
		string incompatible = await GetFailureAsync(assemblies);
		Assert.Contains(LOAD_FAILURE, incompatible);
		Assert.Contains("It was built for version 99.0.0.0 of the compiler, but SymNet uses version 5.", incompatible);

		// The generator itself loads, and only needs the other assembly once it runs.
		const string DEPENDENCY_FAILURE =
			"App/App.csproj (net11.0) has 1 source generator(s) that need an assembly that couldn't be loaded";
		assemblies.CompileGenerator("FirstDraft");
		File.Delete(assemblies.Phrases);
		string missing = await GetFailureAsync(assemblies);
		Assert.Contains(DEPENDENCY_FAILURE, missing);
		Assert.Contains("The first is Generators.NameGenerator: Could not load file or assembly 'Phrases, Version=0.0.0.0", missing);

		// Each of the two files below is listed as an analyzer as well, which is a problem of its own. The one that is in the same
		// folder as the generator is preferred without looking at it first.
		await File.WriteAllTextAsync(assemblies.Phrases, "This isn't an assembly either.", CancellationToken);
		string[] unreadable = await GetFailuresAsync(assemblies);
		Assert.Equal(2, unreadable.Length);
		Assert.Contains("'Phrases/bin/Debug/netstandard2.0/Phrases.dll'", unreadable[0]);
		Assert.Contains(DEPENDENCY_FAILURE, unreadable[1]);

		string neighbor = Path.Combine(Path.GetDirectoryName(assemblies.Generator)!, "Phrases.dll");
		File.Move(assemblies.Phrases, neighbor);
		await File.WriteAllTextAsync(
			Path.Combine(assemblies.Folder, "Directory.Build.targets"),
			$"""
			<Project>
				<ItemGroup Condition="'$(MSBuildProjectName)' == 'App'">
					<Analyzer Include="{neighbor}" />
				</ItemGroup>
			</Project>
			""",
			CancellationToken);
		unreadable = await GetFailuresAsync(assemblies);
		Assert.Equal(2, unreadable.Length);
		Assert.Contains("'Generators/bin/Debug/netstandard2.0/Phrases.dll'", unreadable[0]);
		Assert.Contains(DEPENDENCY_FAILURE, unreadable[1]);
	}

	[Fact]
	public async Task A_source_generator_that_throws_is_a_problem_until_a_rebuild_fixes_it()
	{
		RebuiltAssemblies assemblies = await RebuiltAssemblies.CreateAsync("FailedGenerators");
		using SolutionHost host = new(assemblies.SolutionPath);
		List<WeakReference> contexts = [];
		List<IReadOnlyList<LoadProblem>> allProblems = [];

		assemblies.CompileGeneratorThatRuns("throw new NotReadyException(\"It can't go on.\");");
		Assert.EndsWith(
			"App/App.csproj (net11.0) has 1 source generator(s) that threw an exception, so the source that they should generate is "
				+ "missing from results. If a project of the solution contains them, fix them, build the solution, and then reload it. "
				+ "The first is Generators.NameGenerator: Generators.NotReadyException: It can't go on.",
			await ReloadAndGetFailureAsync());

		// The outer exception only says that the type couldn't be initialized.
		assemblies.CompileGeneratorThatRuns(
			"System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(NotReady).TypeHandle);");
		Assert.EndsWith("Generators.NameGenerator: Generators.NotReadyException: It can't start.", await ReloadAndGetFailureAsync());

		// This has the same type as the exception for a missing assembly.
		assemblies.CompileGeneratorThatRuns("System.IO.File.ReadAllText(\"NoSuchFile.txt\");");
		Assert.Contains("Generators.NameGenerator: System.IO.FileNotFoundException: ", await ReloadAndGetFailureAsync());

		// A generator can report an error on purpose, and still finish.
		assemblies.CompileGeneratorThatRuns(
			"output.ReportDiagnostic(Diagnostic.Create(new DiagnosticDescriptor(\"GEN001\", \"Title\", \"It says so itself.\", "
				+ "\"Test\", DiagnosticSeverity.Error, true), Location.None));");
		await ReloadAsync();
		Assert.Equal(["FirstDraft", "FirstPhrase"], await FindGeneratedTypesAsync(host));

		assemblies.CompileGenerator("SecondDraft");
		await ReloadAsync();
		Assert.Equal(["FirstPhrase", "SecondDraft"], await FindGeneratedTypesAsync(host));

		// The problems are still in memory, and none of them keeps anything of a replaced generator there.
		Assert.Equal(5, contexts.Count);
		foreach (WeakReference context in contexts.SkipLast(1))
		{
			await WaitUntilUnloadedAsync(context);
		}

		Assert.True(contexts[^1].IsAlive);
		Assert.Equal([2, 2, 2, 0, 0], allProblems.Select(static problems => problems.Count));

		async Task ReloadAsync()
		{
			await host.ReloadAsync(CancellationToken);
			allProblems.Add(await host.QueryAsync(static loaded => Task.FromResult(loaded.Problems), CancellationToken));
			contexts.Add(Assert.Single(FindContexts(assemblies)));
		}

		async Task<string> ReloadAndGetFailureAsync()
		{
			await ReloadAsync();

			// The types that it should have generated are missing, so the project doesn't compile either.
			Assert.Equal(["FailedGenerator", "CompileErrors"], allProblems[^1].Select(static problem => problem.Kind));

			return allProblems[^1][0].Message;
		}
	}

	[Fact]
	public async Task Only_analyzers_that_a_build_can_replace_are_loaded_separately()
	{
		RebuiltAssemblies assemblies = await RebuiltAssemblies.CreateAsync("Separate");
		using LoadedSolution loaded = await LoadedSolution.LoadAsync(assemblies.SolutionPath, CancellationToken);
		AnalyzerFileReference[] rebuilt = [.. GetAnalyzers(loaded.Solution)];

		Assert.Equal(
			[assemblies.Generator, assemblies.Phrases],
			rebuilt.Where(static analyzer => analyzer.AssemblyLoader is AnalyzerLoader).Select(static analyzer => analyzer.FullPath).Order());
		Assert.Contains(rebuilt, static analyzer => analyzer.AssemblyLoader is not AnalyzerLoader);

		// A solution that has no such analyzers isn't touched.
		Assert.NotEmpty(GetAnalyzers(_sample.Loaded.Solution));
		Assert.DoesNotContain(GetAnalyzers(_sample.Loaded.Solution), static analyzer => analyzer.AssemblyLoader is AnalyzerLoader);
	}

	private static Task<string[]> FindChangedFilesAsync(SolutionHost host)
	{
		return host.QueryAsync(
			static async loaded =>
			{
				await loaded.CheckFilesAsync(findAll: true, CancellationToken);

				return loaded.FileChanges!.Changes.Select(static change => change.File).ToArray();
			},
			CancellationToken);
	}

	// A context has the path of its folder as its name, which tells it apart from those of tests that run at the same time. The
	// runtime leaves out those that were asked to unload, even if something still uses them.
	[MethodImpl(MethodImplOptions.NoInlining)]
	private static WeakReference[] FindContexts(RebuiltAssemblies assemblies)
	{
		return [.. AssemblyLoadContext.All
			.Where(context => context.Name?.StartsWith(assemblies.Folder, StringComparison.OrdinalIgnoreCase) == true)
			.Select(static context => new WeakReference(context))];
	}

	private static Task<string[]> FindGeneratedTypesAsync(SolutionHost host)
	{
		return host.QueryAsync(
			static async loaded =>
			{
				Assert.Empty(loaded.Problems);
				ImplementationsResult derived = await SolutionQueries.FindImplementationsAsync(
					loaded,
					new SymbolIdentity(new ProjectIdentity("App/App.csproj", "net11.0"), "T:App.Catalog"),
					directOnly: false,
					maxResults: 50,
					CancellationToken);

				return derived.Implementations.Select(static result => result.Type.Name["App.".Length..]).Order().ToArray();
			},
			CancellationToken);
	}

	private static IEnumerable<AnalyzerFileReference> GetAnalyzers(Solution solution)
	{
		return solution.Projects.SelectMany(static project => project.AnalyzerReferences).OfType<AnalyzerFileReference>();
	}

	private static async Task<string> GetFailureAsync(RebuiltAssemblies assemblies)
	{
		return Assert.Single(await GetFailuresAsync(assemblies));
	}

	private static async Task<string[]> GetFailuresAsync(RebuiltAssemblies assemblies)
	{
		using LoadedSolution loaded = await LoadedSolution.LoadAsync(assemblies.SolutionPath, CancellationToken);
		Assert.DoesNotContain(loaded.Problems, static problem => problem.Kind == "FailedGenerator");

		return [.. loaded.Problems
			.Where(static problem => problem.Kind == "FailedAnalyzer")
			.Select(static problem => problem.Message)];
	}

	private static async Task WaitUntilUnloadedAsync(WeakReference context)
	{
		for (int i = 0; i < 50 && context.IsAlive; i++)
		{
			await Task.Delay(20, CancellationToken);
			GC.Collect();
			GC.WaitForPendingFinalizers();
		}

		Assert.False(context.IsAlive);
	}
}
