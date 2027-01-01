using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Operations;
using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Tests the references to members that the compiler uses when code puts an index or a range in brackets.
/// </summary>
[Collection<InheritanceCollection>]
public sealed class ImplicitIndexingTests
{
	private static readonly ProjectIdentity s_contracts = new("Contracts/Contracts.csproj", "net10.0");
	private static readonly ProjectIdentity s_models = new("Models/Models.csproj", "net11.0");
	private static readonly ProjectIdentity s_pluginsNet10 = new("Plugins/Plugins.csproj", "net10.0");
	private static readonly ProjectIdentity s_pluginsNet11 = new("Plugins/Plugins.csproj", "net11.0");

	private readonly LoadedSolution _loaded;

	private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

	public ImplicitIndexingTests(InheritanceCollection.LoadedSolutions solutions)
	{
		_loaded = solutions.Inheritance;
	}

	[Fact]
	public async Task A_range_calls_Slice()
	{
		Assert.Equal(
			[
				"Call: public Tape Slice(int start) => this.Slice(start, this.Length - start);",
				"Call (implicit): _ = tape[1..3];",
				"Call (implicit): _ = tape[2..];",
				"Call (implicit): _ = tape[range];",
				"Call (implicit): _ = tape[s_middle];",
				"Call (implicit): _ = other?[..4];",
				"Call (implicit): _ = other?[..5].Number;",
				"Call (implicit): _ = tape[1..][2..3];",
				"Call (implicit): _ = tape[1..][2..3];",
				"Call: _ = tape.Slice(6, 7);",
				"Call (implicit): _ = other?[1..2][^1].Number;",
			],
			await this.DescribeAsync(s_contracts, "M:Contracts.Tape.Slice(System.Int32,System.Int32)"));

		// A range never calls another overload.
		Assert.Equal(
			["Call: _ = tape.Slice(8);"],
			await this.DescribeAsync(s_contracts, "M:Contracts.Tape.Slice(System.Int32)"));
	}

	[Fact]
	public async Task An_index_uses_the_indexer_that_takes_a_number()
	{
		Assert.Equal(
			[
				"Read: _ = tape[^1];",
				"Read: _ = tape[index];",
				"Read: _ = tape[(Index)2];",
				"Read: _ = tape[^tape.Length];",
				"Write: tape[^3] = tape;",
				"Read: _ = tape[4];",
				"Read: _ = other?[^5];",
				"Read: _ = other?[^6].Number;",
				"Write: other?[^7] = tape;",
				"Write: other?[8] = tape;",
				"Read: _ = other?[9].Number;",
				"Read: _ = other?[1..2][^1].Number;",
				"Write: _ = new Tape { [^1] = tape };",
			],
			await this.DescribeAsync(s_contracts, "P:Contracts.Tape.Item(System.Int32)"));
	}

	[Fact]
	public async Task Length_is_only_read_where_the_code_needs_it()
	{
		// The compiler always chooses it, but numbers that count from the start don't need it, such as those in tape[1..3].
		Assert.Equal(
			[
				"Read: public Tape Slice(int start) => this.Slice(start, this.Length - start);",
				"PatternDependency (implicit): _ = tape[1..3];",
				"Read (implicit): _ = tape[2..];",
				"Read (implicit): _ = tape[range];",
				"Read (implicit): _ = tape[s_middle];",
				"PatternDependency (implicit): _ = other?[..4];",
				"PatternDependency (implicit): _ = other?[..5].Number;",
				"Read (implicit): _ = tape[1..][2..3];",
				"PatternDependency (implicit): _ = tape[1..][2..3];",
				"Read (implicit): _ = tape[^1];",
				"Read (implicit): _ = tape[index];",
				"PatternDependency (implicit): _ = tape[(Index)2];",
				"Read (implicit): _ = tape[^tape.Length];",
				"Read: _ = tape[^tape.Length];",
				"Read (implicit): tape[^3] = tape;",
				"Read (implicit): _ = other?[^5];",
				"Read (implicit): _ = other?[^6].Number;",
				"Read (implicit): other?[^7] = tape;",
				"PatternDependency (implicit): _ = other?[1..2][^1].Number;",
				"Read (implicit): _ = other?[1..2][^1].Number;",
				"Read (implicit): _ = new Tape { [^1] = tape };",
			],
			await this.DescribeAsync(s_contracts, "P:Contracts.Tape.Length"));
	}

	[Fact]
	public async Task Length_is_read_exactly_where_running_the_code_reads_it()
	{
		List<string> expected = [];
		int uses = 0;
		await RunContractsAsync(_loaded, contracts =>
		{
			Type meterType = contracts.GetType("Contracts.Meter", throwOnError: true)!;
			foreach (MethodInfo use in GetUses(contracts, "Contracts.MeterUses"))
			{
				object meter = Activator.CreateInstance(meterType)!;
				_ = use.Invoke(null, [meter]);
				uses++;
				if ((int)meterType.GetProperty("Reads")!.GetValue(meter)! > 0)
				{
					expected.Add($"M:Contracts.MeterUses.{use.Name}(Contracts.Meter)");
				}
			}
		});

		ReferencesResult result = await this.FindAsync(new SymbolIdentity(s_contracts, "P:Contracts.Meter.Length"));

		Assert.InRange(expected.Count, 20, uses - 10);
		Assert.Equal(
			expected.Order(StringComparer.Ordinal),
			result.Projects.Single().Files.Single().Containers
				.Where(static container => container.References.Any(static each => each.Usage == ReferenceUsage.Read))
				.Select(static container => container.DocumentationId!)
				.Order(StringComparer.Ordinal));

		// The compiler chose the length for all of them, except for the two that use a plain number and call the method.
		Assert.Equal(uses - 2, result.TotalReferences);
		Assert.All(
			result.Projects.Single().Files.Single().Containers.SelectMany(static container => container.References),
			static each => Assert.True(each.IsImplicit && each.Usage is ReferenceUsage.Read or ReferenceUsage.PatternDependency));
	}

	[Fact]
	public async Task Indexers_that_a_class_declares_for_Index_and_Range_are_used_instead()
	{
		Assert.Equal(
			["Read: _ = log[^1];", "Write: other?[^2] = 3;"],
			await this.DescribeAsync(s_contracts, "P:Contracts.Log.Item(System.Index)"));
		Assert.Equal(
			["Read: _ = log[1..];", "Read: _ = other?[1..].Length;"],
			await this.DescribeAsync(s_contracts, "P:Contracts.Log.Item(System.Range)"));
		Assert.Empty(await this.DescribeAsync(s_contracts, "P:Contracts.Log.Item(System.Int32)"));
		Assert.Empty(await this.DescribeAsync(s_contracts, "P:Contracts.Log.Length"));
		Assert.Empty(await this.DescribeAsync(s_contracts, "M:Contracts.Log.Slice(System.Int32,System.Int32)"));
	}

	[Fact]
	public async Task Indexers_after_a_question_mark_are_at_their_own_brackets()
	{
		// Each number is unique in its method, so the text at the place shows which brackets it is.
		Assert.Equal(
			["[1]", "[^2]", "[3]", "[4]", "[5]", "[6]", "[7]", "[8]", "[9]", "[10]", "[11]"],
			await this.GetBracketsAsync("P:Contracts.Spindle.Item(System.Int32)", "M:Models.SpindleUses.Chain(Contracts.Spindle,Contracts.Spindle)"));
		Assert.Equal(
			["[\"a\"]"],
			await this.GetBracketsAsync("P:Contracts.Spindle.Item(System.String)", "M:Models.SpindleUses.Chain(Contracts.Spindle,Contracts.Spindle)"));
		Assert.Equal(
			["[1..]"],
			await this.GetBracketsAsync("M:Contracts.Spindle.Slice(System.Int32,System.Int32)", "M:Models.SpindleUses.Chain(Contracts.Spindle,Contracts.Spindle)"));
	}

	[Fact]
	public async Task Indexers_on_the_result_of_the_same_indexer_are_found()
	{
		Assert.Equal(
			[
				"Read: _ = spindle[20][21][22];",
				"Read: _ = spindle[20][21][22];",
				"Read: _ = spindle[20][21][22];",
				"Read: _ = (spindle[23])[^24];",
				"Read: _ = (spindle[23])[^24];",
				"Read: _ = spindle[25]![26];",
				"Read: _ = spindle[25]![26];",
				"Read: spindle[27][28] = spindle;",
				"Write: spindle[27][28] = spindle;",
				"Read: spindle[29][30] ??= spindle;",
				"ReadWrite: spindle[29][30] ??= spindle;",
				"Read: (spindle[31][32], _) = (spindle, 0);",
				"Write: (spindle[31][32], _) = (spindle, 0);",
				"Read: _ = spindle[\"b\"][\"c\"][33];",
			],
			(await this.DescribeAsync(s_contracts, "P:Contracts.Spindle.Item(System.Int32)"))[11..^5]);
		Assert.Equal(
			["Read: _ = spindle?[\"a\"][3];", "Read: _ = spindle[\"b\"][\"c\"][33];", "Read: _ = spindle[\"b\"][\"c\"][33];"],
			await this.DescribeAsync(s_contracts, "P:Contracts.Spindle.Item(System.String)"));
	}

	[Fact]
	public async Task Object_initializers_write_an_element_unless_they_only_change_what_is_in_it()
	{
		string[] uses = await this.DescribeAsync(s_contracts, "P:Contracts.Spindle.Item(System.Int32)");

		Assert.Equal(
			[
				"Write: _ = new Spindle { [1] = other, [^2] = other };",
				"Write: _ = new Spindle { [1] = other, [^2] = other };",
				"Read: _ = new Spindle { [3] = { Number = 4 } };",
				"Write: _ = new Spindle { Next = { [5] = other } };",
				"Documentation: /// <summary>See <see cref=\"Spindle.this[int]\"/>.</summary>",
			],
			uses[^5..]);

		// The same goes for a property, which this initializer can't set at all.
		Assert.Contains(
			"Read: _ = new Spindle { Next = { [5] = other } };",
			await this.DescribeAsync(s_contracts, "P:Contracts.Spindle.Next"));
	}

	[Theory]
	[InlineData("Meters.cs", "Meter", "Contracts/Contracts.csproj", "CS1503")]
	[InlineData("Tapes.cs", "Roll", "Models/Models.csproj", null)]
	public async Task Code_without_a_pattern_dependency_has_an_error_or_uses_another_member(
		string file,
		string type,
		string userProject,
		string? expectedError)
	{
		// Roslyn gives the changed solution back as a new one. The loaded solution and the files on disk stay the same.
		Document document = _loaded.Solution.Projects
			.Single(each => _loaded.GetIdentity(each) == s_contracts)
			.Documents.Single(each => each.Name == file);
		SyntaxNode root = (await document.GetSyntaxRootAsync(CancellationToken))!;
		PropertyDeclarationSyntax length = root.DescendantNodes()
			.OfType<PropertyDeclarationSyntax>()
			.Single(each => each.Identifier.Text == "Length" && ((ClassDeclarationSyntax)each.Parent!).Identifier.Text == type);
		Solution changed = _loaded.Solution.WithDocumentSyntaxRoot(
			document.Id,
			root.RemoveNode(length, SyntaxRemoveOptions.KeepNoTrivia)!);
		Project user = changed.Projects.Single(each => _loaded.GetIdentity(each).Path == userProject);

		// Each of these only has a pattern dependency on the property, and the second class also has a Count property.
		Compilation compilation = (await user.GetCompilationAsync(CancellationToken))!;
		ElementAccessExpressionSyntax use = (await Task.WhenAll(compilation.SyntaxTrees.Select(static tree => tree.GetRootAsync(CancellationToken))))
			.SelectMany(static each => each.DescendantNodes().OfType<ElementAccessExpressionSyntax>())
			.Single(static each => each.ToString() is "meter[1..3]" or "roll[1..3]");
		SemanticModel model = compilation.GetSemanticModel(use.SyntaxTree);
		IEnumerable<string> errors = model.GetDiagnostics(use.Span, CancellationToken)
			.Where(static each => each.Severity == DiagnosticSeverity.Error)
			.Select(static each => each.Id);

		Assert.Equal(expectedError is null ? [] : [expectedError], errors.Distinct());
		Assert.Equal(
			expectedError is null ? "Count" : null,
			(model.GetOperation(use, CancellationToken) as IImplicitIndexerReferenceOperation)?.LengthSymbol.Name);
	}

	[Fact]
	public async Task Only_the_member_that_the_compiler_chooses_is_used()
	{
		// An override is another member than the one that it overrides.
		Assert.Equal(
			["Read (implicit): _ = reel[^1];", "Read (implicit): _ = reel[1..];"],
			await this.DescribeAsync(s_contracts, "P:Contracts.Reel.Length"));
		Assert.Equal(["Read: _ = reel[^1];"], await this.DescribeAsync(s_contracts, "P:Contracts.Reel.Item(System.Int32)"));
		Assert.Equal(
			["Call (implicit): _ = reel[1..];"],
			await this.DescribeAsync(s_contracts, "M:Contracts.Reel.Slice(System.Int32,System.Int32)"));

		// A class with both only needs one of them.
		Assert.Equal(
			["Read (implicit): _ = roll[^1];", "Read (implicit): _ = roll[1..];", "PatternDependency (implicit): _ = roll[1..3];"],
			await this.DescribeAsync(s_contracts, "P:Contracts.Roll`1.Length"));
		Assert.Empty(await this.DescribeAsync(s_contracts, "P:Contracts.Roll`1.Count"));
		Assert.Equal(["Read: _ = roll[^1];"], await this.DescribeAsync(s_contracts, "P:Contracts.Roll`1.Item(System.Int32)"));
		Assert.Equal(
			["Call (implicit): _ = roll[1..];", "Call (implicit): _ = roll[1..3];"],
			await this.DescribeAsync(s_contracts, "M:Contracts.Roll`1.Slice(System.Int32,System.Int32)"));
	}

	[Fact]
	public async Task Members_of_an_interface_are_used_through_a_type_parameter_too()
	{
		Assert.Equal(
			[
				"Read (implicit): _ = track[^1];",
				"Read (implicit): _ = track[1..];",
				"Read (implicit): _ = generic[^2];",
				"Read (implicit): _ = generic[2..];",
			],
			await this.DescribeAsync(s_contracts, "P:Contracts.ITrack.Count"));
		Assert.Equal(
			["Read: _ = track[^1];", "Read: _ = generic[^2];"],
			await this.DescribeAsync(s_contracts, "P:Contracts.ITrack.Item(System.Int32)"));
		Assert.Equal(
			["Call (implicit): _ = track[1..];", "Call (implicit): _ = generic[2..];"],
			await this.DescribeAsync(s_contracts, "M:Contracts.ITrack.Slice(System.Int32,System.Int32)"));
	}

	[Fact]
	public async Task Extension_members_are_used_where_the_type_does_not_have_its_own()
	{
		TypeMembersResult members = await SolutionQueries.GetTypeMembersAsync(
			_loaded,
			new SymbolIdentity(s_models, "T:Models.TapeExtensions"),
			CancellationToken);
		List<string> uses = [];
		foreach (MemberSummary member in members.Members)
		{
			foreach (string use in await this.DescribeAsync(s_models, member.DocumentationId!))
			{
				uses.Add($"{member.Signature} - {use}");
			}
		}

		Assert.Equal(
			[
				"public int this[int index] { get; } - Read: _ = strip[^1];",
				"public Contracts.Strip Slice(int start, int length) - Call (implicit): _ = strip[1..];",
				"public int Length { get; } - Read (implicit): _ = band[^1];",
				"public int Length { get; } - Read (implicit): _ = band[1..];",
				"public int this[int index] { get; } - Read: _ = band[^1];",
				"public Contracts.Band<T> Slice(int start, int length) - Call (implicit): _ = band[1..];",
				"public int this[int index] { get; } - Read (implicit): _ = beam is [5, .. var rest] && rest is not null;",
				"public Contracts.Beam Slice(int start, int length) - Call (implicit): _ = beam is [5, .. var rest] && rest is not null;",
				"public static Contracts.Ribbon Slice(this Contracts.Ribbon ribbon, int start, int length) - Call (implicit): _ = ribbon[1..];",
			],
			uses);
		Assert.Equal(
			["Read (implicit): _ = strip[^1];", "Read (implicit): _ = strip[1..];"],
			await this.DescribeAsync(s_contracts, "P:Contracts.Strip.Length"));
		Assert.Equal(
			["Read (implicit): _ = ribbon[1..];"],
			await this.DescribeAsync(s_contracts, "P:Contracts.Ribbon.Count"));
	}

	[Fact]
	public async Task References_are_in_exactly_the_target_frameworks_that_make_them()
	{
		const string SLICE = "M:Plugins.Spool.Slice(System.Int32,System.Int32)";

		// Another project sees each of the two target frameworks.
		Assert.Equal(
			["Call (implicit): public Plugins.Spool Use(Plugins.Spool spool) => spool[4..];", "Call (implicit): _ = spool[range];"],
			await this.DescribeAsync(s_pluginsNet10, SLICE));
		Assert.Equal(
			["Call (implicit): _ = spool[1..];", "Call (implicit): _ = spool[range];", "Call (implicit): _ = spool[3..];"],
			await this.DescribeAsync(s_pluginsNet11, SLICE));
		Assert.Equal(
			["Read (implicit): public Plugins.Spool Use(Plugins.Spool spool) => spool[4..];", "Read (implicit): _ = spool[range];"],
			await this.DescribeAsync(s_pluginsNet10, "P:Plugins.Spool.Count"));
	}

	[Fact]
	public async Task Members_of_file_local_types_with_the_same_id_are_kept_apart()
	{
		SymbolIdentity slice = new(s_pluginsNet11, "M:Plugins.Clip.Slice(System.Int32,System.Int32)", "Plugins/Spools.cs");

		Assert.Equal(
			["Call (implicit): public Clip Slice(int start, int length) => this[1..];"],
			Describe(await this.FindAsync(slice)));
		Assert.Equal(
			["Call (implicit): public Clip Slice(int start, int length) => this[2..];"],
			Describe(await this.FindAsync(slice with { SourceFile = "Plugins/Charms.cs" })));
	}

	[Theory]
	[InlineData("M:Contracts.Tape.Slice(System.Int32,System.Int32)", 11)]
	[InlineData("P:Contracts.Tape.Item(System.Int32)", 13)]
	[InlineData("P:Contracts.Tape.Length", 21)]
	public async Task Every_limit_returns_the_first_references_in_order_and_counts_all(string documentationId, int total)
	{
		SymbolIdentity id = new(s_contracts, documentationId);
		(string File, int Line, int Column)[] all = GetPlaces(await this.FindAsync(id));
		Assert.Equal(total, all.Length);
		Assert.Equal(all.Distinct().OrderBy(static each => each.File, StringComparer.Ordinal).ThenBy(static each => each.Line).ThenBy(static each => each.Column), all);

		for (int limit = 1; limit <= total; limit++)
		{
			ReferencesResult result = await this.FindAsync(id, limit);

			Assert.Equal(total, result.TotalReferences);
			Assert.Equal(all.Take(limit), GetPlaces(result));
		}

		static (string File, int Line, int Column)[] GetPlaces(ReferencesResult result)
		{
			return [
				.. from project in result.Projects
				   from file in project.Files
				   from container in file.Containers
				   from reference in container.References
				   select (file.File, reference.Line, reference.Column)];
		}
	}

	/// <summary>
	/// Compiles the project that declares the fixture's contracts, and runs code in it.
	/// </summary>
	/// <remarks>
	/// What the code does when it runs doesn't depend on how SymNet or Roslyn's public model describe it.
	/// </remarks>
	internal static async Task RunContractsAsync(LoadedSolution loaded, Action<Assembly> run)
	{
		Project project = loaded.Solution.Projects.Single(each => loaded.GetIdentity(each) == s_contracts);
		using MemoryStream assembly = new();
		EmitResult emitted = (await project.GetCompilationAsync(CancellationToken))!.Emit(assembly, cancellationToken: CancellationToken);
		Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
		assembly.Position = 0;
		AssemblyLoadContext context = new(name: null, isCollectible: true);
		try
		{
			run(context.LoadFromStream(assembly));
		}
		finally
		{
			context.Unload();
		}
	}

	internal static IEnumerable<MethodInfo> GetUses(Assembly assembly, string type)
	{
		return assembly.GetType(type, throwOnError: true)!
			.GetMethods(BindingFlags.Public | BindingFlags.Static)
			.Where(static method => !method.IsGenericMethod);
	}

	private static string[] Describe(ReferencesResult result)
	{
		return [
			.. from project in result.Projects
			   from file in project.Files
			   from container in file.Containers
			   from reference in container.References
			   select $"{reference.Usage}{(reference.IsImplicit ? " (implicit)" : "")}: {reference.Text}"];
	}

	private async Task<string[]> DescribeAsync(ProjectIdentity project, string documentationId)
	{
		return Describe(await this.FindAsync(new SymbolIdentity(project, documentationId)));
	}

	private async Task<string[]> GetBracketsAsync(string documentationId, string container)
	{
		ReferencesResult result = await this.FindAsync(new SymbolIdentity(s_contracts, documentationId));
		string[] lines = await File.ReadAllLinesAsync(
			Path.Combine(Path.GetDirectoryName(_loaded.FullPath)!, "Models", "Spindles.cs"),
			CancellationToken);

		return [
			.. from project in result.Projects
			   from file in project.Files
			   from each in file.Containers
			   where each.DocumentationId == container
			   from reference in each.References
			   let rest = lines[reference.Line - 1][(reference.Column - 1)..]
			   select rest[..(rest.IndexOf(']') + 1)]];
	}

	private Task<ReferencesResult> FindAsync(SymbolIdentity id, int maxResults = int.MaxValue)
	{
		return SolutionQueries.FindReferencesAsync(_loaded, id, maxResults, includeUnresolved: false, CancellationToken);
	}
}
