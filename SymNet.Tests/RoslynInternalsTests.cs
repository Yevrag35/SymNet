using System.Collections.Immutable;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.FindSymbols;
using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Tests that the Roslyn internals still exist and behave as SymNet expects.
/// </summary>
/// <remarks>
/// When one of these fails after an upgrade of the Roslyn packages, look at what Roslyn changed before anything else.
/// </remarks>
public sealed class RoslynInternalsTests
{
	private readonly Solution _solution;

	private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

	public RoslynInternalsTests(SampleSolutionFixture sample)
	{
		_solution = sample.Loaded.Solution;
	}

	[Fact]
	public async Task Member_search_does_not_go_back_down_to_other_implementations()
	{
		Compilation shapes = await this.GetCompilationAsync("Shapes(net11.0)");
		ISymbol area = shapes.GetTypeByMetadataName("Shapes.Circle")!.GetMembers("Area").Single();

		ImmutableArray<ReferencedSymbol> oneWay =
			await this.FindMemberReferencesAsync(area);
		IEnumerable<ReferencedSymbol> everything =
			await SymbolFinder.FindReferencesAsync(area, _solution, CancellationToken);

		Assert.Contains("Shapes.IShape.Area", Names(oneWay));
		Assert.DoesNotContain("Shapes.Square.Area", Names(oneWay));

		// If this no longer holds, the public search might have become good enough to use.
		Assert.Contains("Shapes.Square.Area", Names(everything));

		static IEnumerable<string> Names(IEnumerable<ReferencedSymbol> groups)
		{
			return groups.Select(static group => group.Definition.ToDisplayString());
		}
	}

	[Fact]
	public async Task Member_search_finds_the_same_references_as_the_public_search()
	{
		int compared = 0;
		foreach (Project project in _solution.Projects)
		{
			Compilation compilation = (await project.GetCompilationAsync(CancellationToken))!;
			foreach (ISymbol member in compilation.GetSymbolsWithName(static _ => true, SymbolFilter.Member, CancellationToken))
			{
				ReferencedSymbol[] expected = [.. await SymbolFinder.FindReferencesAsync(member, _solution, CancellationToken)];
				ImmutableArray<ReferencedSymbol> actual =
					await this.FindMemberReferencesAsync(member);

				Assert.Contains(actual, group => SymbolEqualityComparer.Default.Equals(group.Definition, member));
				foreach (ReferencedSymbol group in actual)
				{
					ReferencedSymbol match = Assert.Single(expected, candidate =>
						SymbolEqualityComparer.Default.Equals(candidate.Definition, group.Definition));
					Assert.Equal(Places(match), Places(group));
				}

				compared++;
			}
		}

		Assert.True(compared > 50, $"Only {compared} members were compared.");

		static IEnumerable<string> Places(ReferencedSymbol group)
		{
			return group.Locations
				.Select(static reference => $"{reference.Document.Project.Name} {reference.Location} {reference.IsImplicit}")
				.Order(StringComparer.Ordinal);
		}
	}

	[Fact]
	public async Task Written_references_are_told_apart_from_the_rest()
	{
		Compilation rendering = await this.GetCompilationAsync("Rendering");
		ISymbol limit = rendering.GetTypeByMetadataName("Rendering.Gauge")!.GetMembers("_limit").Single();

		ImmutableArray<ReferencedSymbol> groups =
			await this.FindMemberReferencesAsync(limit);

		HashSet<string> limitations = [];

		// The constructor sets the field, and a method below it reads the field.
		Assert.Equal(
			[true, false],
			groups.SelectMany(static group => group.Locations)
				.OrderBy(static reference => reference.Location.SourceSpan.Start)
				.Select(reference => RoslynInternals.Default.IsWrittenTo(reference, limitations)));
		Assert.Empty(limitations);
	}

	[Fact]
	public async Task Read_errors_are_kept_for_files_that_could_not_be_read_and_only_for_those()
	{
		string directory = Path.Combine(AppContext.BaseDirectory, "ReadErrors");
		_ = Directory.CreateDirectory(directory);
		using AdhocWorkspace workspace = new();
		Project project = workspace.AddProject("ReadErrors", LanguageNames.CSharp);

		Document missing = AddDocument("Missing.cs", content: null);
		Document locked = AddDocument("Locked.cs", "class Locked;");
		Document denied = AddDocument("Denied.cs", "class Denied;");
		Document readable = AddDocument("Readable.cs", "class Readable;");
		Document empty = AddDocument("Empty.cs", "");
		Document onlyMark = AddDocument("OnlyMark.cs", "\uFEFF");

		int[] lengths;
		SetReadable(denied.FilePath!, isReadable: false);
		try
		{
			using FileStream handle = new(locked.FilePath!, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

			// Roslyn keeps trying to read each of the files for a while, so this reads them all at the same time.
			lengths = await Task.WhenAll(new[] { missing, locked, denied, readable, empty, onlyMark }.Select(static async document =>
				(await document.GetSyntaxTreeAsync(CancellationToken))!.Length));
		}
		finally
		{
			SetReadable(denied.FilePath!, isReadable: true);
		}

		// The check while loading relies on this: a file that couldn't be read always has an empty tree.
		Assert.Equal([0, 0, 0, "class Readable;".Length, 0, 0], lengths);

		// Every file can be read by now, except for the one that can't exist. The errors have to be the original ones.
		File.Delete(readable.FilePath!);
		Assert.Contains("Could not find file", await RoslynInternals.Default.GetReadErrorAsync(missing, CancellationToken));
		Assert.Contains("being used by another process", await RoslynInternals.Default.GetReadErrorAsync(locked, CancellationToken));
		Assert.Contains("is denied", await RoslynInternals.Default.GetReadErrorAsync(denied, CancellationToken));
		Assert.Null(await RoslynInternals.Default.GetReadErrorAsync(readable, CancellationToken));
		Assert.Null(await RoslynInternals.Default.GetReadErrorAsync(empty, CancellationToken));
		Assert.Null(await RoslynInternals.Default.GetReadErrorAsync(onlyMark, CancellationToken));

		Document AddDocument(string name, string? content)
		{
			string path = Path.Combine(directory, name);
			if (content is not null)
			{
				File.WriteAllText(path, content);
			}

			return workspace.AddDocument(DocumentInfo.Create(
				DocumentId.CreateNewId(project.Id),
				name,
				loader: new FileTextLoader(path, defaultEncoding: null),
				filePath: path));
		}
	}

	[Fact]
	public async Task Generator_results_are_those_of_the_only_run_and_tell_exceptions_from_diagnostics()
	{
		DiagnosticDescriptor descriptor = new("TEST001", "Title", "It says so itself.", "Test", DiagnosticSeverity.Error, isEnabledByDefault: true);
		InvalidOperationException exception = new("It can't go on.");
		int runs = 0;
		using AdhocWorkspace workspace = new();
		Project project = workspace.CurrentSolution
			.AddProject("Generated", "Generated", LanguageNames.CSharp)
			.AddAnalyzerReference(new GeneratorReference(
				new ActionGenerator(output =>
				{
					runs++;
					output.AddSource("Generated.g.cs", "class Generated;");
				}),
				new ActionGenerator(output => output.ReportDiagnostic(Diagnostic.Create(descriptor, Location.None))),
				new ActionGenerator(_ => throw exception)));

		Compilation compilation = (await project.GetCompilationAsync(CancellationToken))!;
		GeneratorDriverRunResult run = (await RoslynInternals.Default.GetGeneratorRunAsync(project, CancellationToken))!;
		_ = await RoslynInternals.Default.GetGeneratorRunAsync(project, CancellationToken);

		Assert.Equal(1, runs);
		Assert.Equal([null, null, exception], run.Results.Select(static result => result.Exception));
		Assert.Equal(
			Assert.Single(compilation.SyntaxTrees).ToString(),
			Assert.Single(run.Results[0].GeneratedSources).SourceText.ToString());
		Assert.Empty(run.Results[0].Diagnostics);
		Assert.Equal("TEST001", Assert.Single(run.Results[1].Diagnostics).Id);

		// If this no longer holds, the public diagnostics might have become good enough to use.
		Assert.Empty(compilation.GetDiagnostics(CancellationToken).Where(static diagnostic => diagnostic.Id is "TEST001" or "CS8785"));
	}

	[Fact]
	public async Task A_project_without_source_generators_has_no_generator_results()
	{
		using AdhocWorkspace workspace = new();
		Project project = workspace.AddProject("Plain", LanguageNames.CSharp);

		Assert.Null(await RoslynInternals.Default.GetGeneratorRunAsync(project, CancellationToken));
	}

	[Fact]
	public async Task Public_search_does_not_replace_the_internal_one_for_an_accessor()
	{
		Compilation shapes = await this.GetCompilationAsync("Shapes(net11.0)");
		IPropertySymbol area = (IPropertySymbol)shapes.GetTypeByMetadataName("Shapes.IShape")!.GetMembers("Area").Single();
		IMethodSymbol getter = area.GetMethod!;

		AnalysisException exception = await Assert.ThrowsAsync<AnalysisException>(() =>
			BrokenRoslyn.Create(RoslynChange.LostMember).FindMemberReferencesAsync(getter, _solution, new HashSet<string>(), CancellationToken));
		Assert.Contains("Search for its property instead", exception.Message);

		// The property is read in three places. If the public search ever finds them too, it can replace the internal one.
		Assert.Equal(3, Count(await this.FindMemberReferencesAsync(getter)));
		Assert.Equal(0, Count(await SymbolFinder.FindReferencesAsync(getter, _solution, CancellationToken)));

		int Count(IEnumerable<ReferencedSymbol> groups)
		{
			return groups
				.Where(group => SymbolEqualityComparer.Default.Equals(group.Definition, getter))
				.Sum(static group => group.Locations.Count());
		}
	}

	[Fact]
	public async Task Errors_inside_Roslyn_are_not_mistaken_for_an_incompatibility()
	{
		Compilation shapes = await this.GetCompilationAsync("Shapes(net11.0)");
		ISymbol area = shapes.GetTypeByMetadataName("Shapes.IShape")!.GetMembers("Area").Single();
		Project project = _solution.Projects.First();
		Document document = project.Documents.First();
		HashSet<string> limitations = [];

		// The first fails while it runs, with an exception that would mean an incompatibility if the call itself threw it. The
		// second fails at the call, but not because anything is missing.
		RoslynInternals failsLater = new()
		{
			GeneratorRunAccessor = static (_, _) =>
				ValueTask.FromException<GeneratorDriverRunResult?>(new MissingMethodException("Later")),
			MemberReferencesAccessor = static (_, _, _) =>
				Task.FromException<ImmutableArray<ReferencedSymbol>>(new MissingMethodException("Later")),
			ReadErrorAccessor = static (_, _) => Task.FromException<string?>(new TypeLoadException("Later")),
		};
		RoslynInternals failsAtOnce = new()
		{
			GeneratorRunAccessor = static (_, _) => throw new InvalidOperationException("At once"),
			IsWrittenToAccessor = static _ => throw new InvalidOperationException("At once"),
			MemberReferencesAccessor = static (_, _, _) => throw new InvalidOperationException("At once"),
			ReadErrorAccessor = static (_, _) => throw new InvalidOperationException("At once"),
		};

		_ = await Assert.ThrowsAsync<MissingMethodException>(() =>
			failsLater.FindMemberReferencesAsync(area, _solution, limitations, CancellationToken));
		_ = await Assert.ThrowsAsync<TypeLoadException>(() => failsLater.GetReadErrorAsync(document, CancellationToken));
		_ = await Assert.ThrowsAsync<MissingMethodException>(() => failsLater.GetGeneratorRunAsync(project, CancellationToken));
		_ = await Assert.ThrowsAsync<InvalidOperationException>(() =>
			failsAtOnce.FindMemberReferencesAsync(area, _solution, limitations, CancellationToken));
		_ = await Assert.ThrowsAsync<InvalidOperationException>(() => failsAtOnce.GetReadErrorAsync(document, CancellationToken));
		_ = await Assert.ThrowsAsync<InvalidOperationException>(() => failsAtOnce.GetGeneratorRunAsync(project, CancellationToken));
		_ = Assert.Throws<InvalidOperationException>(() => { _ = failsAtOnce.IsWrittenTo(default, limitations); });
		Assert.Empty(limitations);
	}

	/// <summary>
	/// Finds references with the internal search, and makes sure that the public one didn't take its place.
	/// </summary>
	private async Task<ImmutableArray<ReferencedSymbol>> FindMemberReferencesAsync(ISymbol member)
	{
		HashSet<string> limitations = [];
		ImmutableArray<ReferencedSymbol> groups =
			await RoslynInternals.Default.FindMemberReferencesAsync(member, _solution, limitations, CancellationToken);
		Assert.Empty(limitations);

		return groups;
	}

	private async Task<Compilation> GetCompilationAsync(string projectName)
	{
		return (await _solution.Projects.Single(project => project.Name == projectName).GetCompilationAsync(CancellationToken))!;
	}

	/// <summary>
	/// Allows or denies the current user to read a file.
	/// </summary>
	private static void SetReadable(string path, bool isReadable)
	{
		if (!OperatingSystem.IsWindows())
		{
			File.SetUnixFileMode(path, UnixFileMode.UserWrite | (isReadable ? UnixFileMode.UserRead : UnixFileMode.None));

			return;
		}

		using WindowsIdentity user = WindowsIdentity.GetCurrent();
		FileInfo file = new(path);
		FileSecurity security = file.GetAccessControl();
		FileSystemAccessRule rule = new(user.User!, FileSystemRights.ReadData, AccessControlType.Deny);
		if (isReadable)
		{
			_ = security.RemoveAccessRule(rule);
		}
		else
		{
			security.AddAccessRule(rule);
		}

		file.SetAccessControl(security);
	}

	/// <summary>
	/// Represents a source generator that only runs the code of a test.
	/// </summary>
	private sealed class ActionGenerator(Action<SourceProductionContext> action) : IIncrementalGenerator
	{
		public void Initialize(IncrementalGeneratorInitializationContext context)
		{
			context.RegisterSourceOutput(context.CompilationProvider, (output, _) => action(output));
		}
	}

	/// <summary>
	/// Represents source generators that are already in memory.
	/// </summary>
	private sealed class GeneratorReference(params IIncrementalGenerator[] generators) : AnalyzerReference
	{
		private readonly ImmutableArray<ISourceGenerator> _generators =
			[.. generators.Select(static generator => generator.AsSourceGenerator())];

		public override string? FullPath => null;

		public override object Id => this;

		public override ImmutableArray<DiagnosticAnalyzer> GetAnalyzers(string language)
		{
			return [];
		}

		public override ImmutableArray<DiagnosticAnalyzer> GetAnalyzersForAllLanguages()
		{
			return [];
		}

		public override ImmutableArray<ISourceGenerator> GetGenerators(string language)
		{
			return _generators;
		}

		public override ImmutableArray<ISourceGenerator> GetGeneratorsForAllLanguages()
		{
			return _generators;
		}
	}
}
