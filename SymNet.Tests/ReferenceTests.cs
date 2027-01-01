using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Text;
using SymNet.Analysis;
using SymNet.Mcp;

namespace SymNet.Tests;

public sealed class ReferenceTests : IClassFixture<ReferenceTests.LoadedReferences>
{
	private static readonly ProjectIdentity s_app = new("App/App.csproj", "net11.0");
	private static readonly ProjectIdentity s_library = new("Library/Library.csproj", "net11.0");

	private readonly LoadedSolution _loaded;
	private readonly LoadedSolution _sample;

	public ReferenceTests(LoadedReferences references, SampleSolutionFixture sample)
	{
		_loaded = references.Loaded;
		_sample = sample.Loaded;
	}

	[Fact]
	public async Task References_to_a_member_leave_out_related_and_unrelated_members_with_the_same_name()
	{
		ReferencesResult result = await this.FindAsync("M:Library.Bell.Ring");

		Assert.Equal(new SymbolIdentity(s_library, "M:Library.Bell.Ring"), result.Symbol);
		Assert.Equal(
			[
				"Uses.cs:12 in P:App.Uses.Name",
				"Uses.cs:17 in M:App.Uses.RingAll(Library.IAlarm,Library.Bell,Library.Siren,Library.Phone)",
				"Uses.cs:20 in M:App.Uses.RingAll(Library.IAlarm,Library.Bell,Library.Siren,Library.Phone)",
				"Uses.cs:21 in M:App.Uses.RingAll(Library.IAlarm,Library.Bell,Library.Siren,Library.Phone)",
				"Gaps.cs:12 (candidate) in M:Broken.Gaps.Check(Library.Bell)",
				"Alarms.cs:37 in M:Library.Siren.Ring",
				$"Alarms.cs:63 in {await this.GetExtensionMemberIdAsync()}",
				$"Alarms.cs:64 in {await this.GetExtensionMemberIdAsync()}",
			],
			Describe(result));
		Assert.Equal(8, result.TotalReferences);

		ReferenceSummary first = result.Projects[0].Files[0].Containers[0].References[0];
		Assert.Equal("public string Name => nameof(Bell.Ring);", first.Text);
		Assert.Equal(36, first.Column);
	}

	[Fact]
	public async Task Every_member_found_resolves_back_to_itself()
	{
		HashSet<string> kinds = [];
		foreach (LoadedSolution loaded in new[] { _loaded, _sample })
		{
			// These find every type whose name has a vowel, which is enough to cover each kind of member.
			HashSet<SymbolIdentity> types = [];
			foreach (string letter in new[] { "a", "e", "i", "o", "u" })
			{
				TypeSearchResult found = await SolutionQueries.FindTypesAsync(
					loaded,
					letter,
					exactOnly: false,
					int.MaxValue,
					TestContext.Current.CancellationToken);
				types.UnionWith(found.Types.Select(static type => type.Id));
			}

			foreach (SymbolIdentity type in types)
			{
				TypeMembersResult members = await SolutionQueries.GetTypeMembersAsync(
					loaded,
					type,
					TestContext.Current.CancellationToken);
				foreach (MemberSummary member in members.Members)
				{
					SymbolIdentity id = type with { DocumentationId = member.DocumentationId! };
					ReferencesResult references = await SolutionQueries.FindReferencesAsync(
						loaded,
						id,
						maxResults: 1,
						includeUnresolved: false,
						TestContext.Current.CancellationToken);

					Assert.Equal(id, references.Symbol);
					_ = kinds.Add(member.Kind);
				}
			}
		}

		// The IDs of these members differ the most from their names. The method that contains top-level statements does too,
		// but it has the same kind as any other method.
		Assert.Superset(
			new HashSet<string>(["Constructor", "Conversion", "ExplicitInterfaceImplementation", "Property", "UserDefinedOperator"]),
			kinds);
		TypeMembersResult program = await SolutionQueries.GetTypeMembersAsync(
			_loaded,
			new SymbolIdentity(s_app, "T:Program"),
			TestContext.Current.CancellationToken);
		Assert.Equal("M:Program.{Main}$(System.String[])", Assert.Single(program.Members).DocumentationId);
	}

	[Fact]
	public async Task References_to_a_type_include_its_constructors_and_aliases()
	{
		ReferencesResult result = await this.FindAsync("T:Library.Bell");

		Assert.Equal(
			[
				"Uses.cs:2 in nothing",
				"Uses.cs:6 in T:App.Uses",
				"Uses.cs:10 in F:App.Uses._bell",
				"Uses.cs:10 (implicit) in F:App.Uses._bell",
				"Uses.cs:12 in P:App.Uses.Name",
				"Uses.cs:14 in M:App.Uses.RingAll(Library.IAlarm,Library.Bell,Library.Siren,Library.Phone)",
				"Uses.cs:21 in M:App.Uses.RingAll(Library.IAlarm,Library.Bell,Library.Siren,Library.Phone)",
				"Uses.cs:24 in M:App.Uses.Extend(Library.Bell)",
				"Uses.cs:30 in M:App.Uses.Hide(Library.Bell,System.Object)",
				"Uses.cs:32 in M:App.Uses.Hide(Library.Bell,System.Object)",
				"Uses.cs:32 in M:App.Uses.Hide(Library.Bell,System.Object)",
				"CharacterReferences.cs:10 in M:Broken.CharacterReferences.Check",
				"Escapes.cs:8 in M:Broken.Escapes.Check(Library.Bell)",
				"Gaps.cs:8 in M:Broken.Gaps.Check(Library.Bell)",
				"Alarms.cs:15 in M:Library.Bell.#ctor(System.Int32)",
				"Alarms.cs:32 in M:Library.Bell.op_Addition(Library.Bell,Library.Bell)",
				"Alarms.cs:32 in M:Library.Bell.op_Addition(Library.Bell,Library.Bell)",
				"Alarms.cs:32 in M:Library.Bell.op_Addition(Library.Bell,Library.Bell)",
				"Alarms.cs:35 in T:Library.Siren",
				"Alarms.cs:59 in T:Library.BellExtensions",
			],
			Describe(result));
		Assert.Null(result.RelatedMembers);
	}

	[Theory]
	[InlineData("M:Library.Bell.#ctor", "Uses.cs:10 (implicit)", "Alarms.cs:15")]
	[InlineData("M:Library.Bell.#ctor(System.Int32)", "Uses.cs:32")]
	[InlineData("M:Library.Bell.Dispose", "Uses.cs:32 (implicit)")]
	[InlineData("M:Library.Bell.op_Addition(Library.Bell,Library.Bell)", "Uses.cs:34")]
	[InlineData("M:Library.Bell.ToString", "Uses.cs:38")]
	[InlineData("P:Library.Bell.Volume", "CharacterReferences.cs:10", "Escapes.cs:19", "Alarms.cs:17")]
	[InlineData("M:Library.IAlarm.Ring", "Uses.cs:16")]
	[InlineData("M:Library.Siren.Ring", "Uses.cs:18")]
	[InlineData("M:Library.Siren.ToString")]
	[InlineData("M:Library.Gong.Library#IAlarm#Ring")]
	[InlineData("T:Library.LoudAttribute", "Uses.cs:7")]
	public async Task References_are_found_however_the_source_makes_them(string documentationId, params string[] expected)
	{
		ReferencesResult result = await this.FindAsync(documentationId);

		Assert.Equal(expected, Describe(result).Select(static reference => reference.Split(" in ")[0]));
	}

	[Theory]
	[InlineData(
		"T:App.Gadget",
		"Using: using Tool = App.Gadget;",
		"BaseType: public class SpecialGadget : Gadget",
		"Documentation: /// <summary>Uses a <see cref=\"Gadget\"/> for something different on each line.</summary>",
		"Constraint: where T : Gadget",
		"MemberType: private readonly Gadget? _first;",
		"MemberType: public Gadget[] All { get; } = new Gadget[2];",
		"CreateArray: public Gadget[] All { get; } = new Gadget[2];",
		"TypeArgument: public List<Gadget> Listed => [];",
		"ReturnType: public (Gadget Made, int Number) Make(int number) => (new Gadget(), number);",
		"Create: public (Gadget Made, int Number) Make(int number) => (new Gadget(), number);",
		"ParameterType: public object? Convert(object any, Tool tool)",
		"VariableType: App.Gadget cast = (Gadget)any;",
		"Cast: App.Gadget cast = (Gadget)any;",
		"VariableType: Gadget created = new();",
		"Create: Gadget created = new();",
		"VariableType: foreach (Gadget each in this.All)",
		"MemberAccess: Gadget.Run();",
		"TypeCheck: _ = any is Gadget;",
		"TypeCheck: _ = any is not Gadget { Size: 1 };",
		"Catch: catch (Gadget)",
		"MemberAccess: _ = new App.Gadget.Part();",
		"TypeOf: Console.WriteLine(typeof(Gadget));",
		"NameOf: Console.WriteLine(nameof(Gadget.Size));",
		"Other: Console.WriteLine(default(Gadget));",
		"Cast: return any as Gadget;",
		"Documentation: /// <summary>Uses <see cref=\"Gadget.Count\"/> and other members for something different on each line.</summary>",
		"ParameterType: public void Change(Gadget gadget, Gadget? other)",
		"ParameterType: public void Change(Gadget gadget, Gadget? other)",
		"Create: _ = new Gadget { Count = 7 };")]
	[InlineData(
		"F:App.Gadget.Count",
		"Documentation: /// <summary>Uses <see cref=\"Gadget.Count\"/> and other members for something different on each line.</summary>",
		"Write: gadget.Count = gadget.Count + 1;",
		"Read: gadget.Count = gadget.Count + 1;",
		"ReadWrite: gadget.Count += 2;",
		"ReadWrite: gadget.Count++;",
		"Write: (gadget.Count, _) = (3, 4);",
		"Write: _ = int.TryParse(\"5\", out gadget.Count);",
		"ReadWrite: _ = Interlocked.Increment(ref gadget.Count);",
		"ReadWrite: ref int count = ref gadget.Count;",
		"Write: other?.Count = 6;",
		"Write: _ = new Gadget { Count = 7 };",
		"Read: _ = gadget is { Count: 8 };",
		"NameOf: _ = nameof(gadget.Count);",
		"Read: _ = new { gadget.Count };")]
	[InlineData(
		"P:App.Gadget.Item(System.Int32)",
		"Write: gadget[0] = gadget[1];",
		"Read: gadget[0] = gadget[1];",
		"ReadWrite: gadget[2]++;")]
	[InlineData(
		"E:App.Gadget.Changed",
		"Read: public void Raise() => Changed?.Invoke();",
		"Subscribe: gadget.Changed += gadget.Raise;",
		"Unsubscribe: gadget.Changed -= gadget.Raise;")]
	[InlineData(
		"M:App.Gadget.Raise",
		"MethodGroup: gadget.Changed += gadget.Raise;",
		"MethodGroup: gadget.Changed -= gadget.Raise;",
		"Call: gadget.Raise();",
		"Call: other?.Raise();")]
	public async Task Usage_says_what_the_code_does(string documentationId, params string[] expected)
	{
		ReferencesResult result = await this.FindAsync(documentationId);

		Assert.Equal(expected, GetReferences(result).Select(static reference => $"{reference.Usage}: {reference.Text}"));
	}

	[Theory]
	[InlineData("M:Library.Bell.#ctor", "Create", "Call")]
	[InlineData("M:Library.Bell.Dispose", "Call")]
	[InlineData("M:Library.Bell.op_Addition(Library.Bell,Library.Bell)", "Call")]
	[InlineData("T:Library.IAlarm", "ParameterType", "BaseType", "BaseType", "ExplicitImplementation")]
	[InlineData("T:Library.LoudAttribute", "Attribute")]
	public async Task Usage_is_known_for_references_without_an_ordinary_name(string documentationId, params string[] expected)
	{
		ReferencesResult result = await this.FindAsync(documentationId);

		Assert.Equal(expected, GetReferences(result).Select(static reference => reference.Usage.ToString()));
	}

	[Fact]
	public async Task References_to_an_extension_member_include_calls_to_its_static_form()
	{
		ReferencesResult result = await this.FindAsync(await this.GetExtensionMemberIdAsync());

		Assert.Equal(
			["Uses.cs:26 in M:App.Uses.Extend(Library.Bell)", "Uses.cs:27 in M:App.Uses.Extend(Library.Bell)"],
			Describe(result));
	}

	[Theory]
	[InlineData("M:Library.Bell.Ring", "Implements M:Library.IAlarm.Ring", "OverriddenBy M:Library.Siren.Ring")]
	[InlineData(
		"M:Library.IAlarm.Ring",
		"ImplementedBy M:Library.Bell.Ring",
		"ImplementedBy M:Library.Gong.Library#IAlarm#Ring",
		"OverriddenBy M:Library.Siren.Ring")]
	[InlineData("M:Library.Siren.Ring", "Overrides M:Library.Bell.Ring", "Implements M:Library.IAlarm.Ring")]
	[InlineData("M:Library.Gong.Library#IAlarm#Ring", "Implements M:Library.IAlarm.Ring")]
	[InlineData(
		"M:Library.Siren.ToString",
		"Overrides M:Library.Bell.ToString",
		"Overrides M:System.Object.ToString (outside the solution)")]
	[InlineData(
		"M:Library.Tape.DisposeAsync",
		"Overrides M:System.IO.Stream.DisposeAsync (outside the solution)",
		"Implements M:System.IAsyncDisposable.DisposeAsync (outside the solution)")]
	[InlineData("M:Library.Phone.Ring")]
	public async Task Related_members_are_listed(string documentationId, params string[] expected)
	{
		ReferencesResult result = await this.FindAsync(documentationId);

		Assert.Equal(
			expected,
			result.RelatedMembers!.SelectMany(static group => group.DocumentationIds.Select(id =>
				$"{group.Relation} {id}{(group.Project is null ? " (outside the solution)" : "")}")));
	}

	[Theory]
	[InlineData("T:Library.Bell")]
	[InlineData("M:Library.Bell.Ring")]
	[InlineData("M:Library.IAlarm.Ring")]
	[InlineData("M:Library.Siren.ToString")]
	[InlineData("T:App.Gadget")]
	[InlineData("F:App.Gadget.Count")]
	public async Task Every_id_in_a_result_can_be_asked_about(string documentationId)
	{
		ReferencesResult result = await this.FindAsync(documentationId);

		Assert.NotEmpty(GetIdentities(result));
		foreach (SymbolIdentity id in GetIdentities(result))
		{
			Assert.Equal(id, (await FindAsync(_loaded, id)).Symbol);
		}
	}

	[Theory]
	[InlineData("P:Library.Crate`1.Item")]
	[InlineData("M:Library.Crate`1.System#Collections#IEnumerable#GetEnumerator")]
	[InlineData("M:Library.Crate`1.System#IComparable{Library#Crate{T}}#CompareTo(Library.Crate{`0})")]
	public async Task A_member_that_Roslyn_cannot_find_by_its_id_can_be_asked_about(string documentationId)
	{
		ReferencesResult result = await this.FindAsync(documentationId);

		Assert.Equal(documentationId, result.Symbol.DocumentationId);
	}

	[Fact]
	public async Task A_member_of_a_file_local_type_needs_its_source_file()
	{
		ProjectIdentity rendering = new("Rendering/Rendering.csproj", "net11.0");
		SymbolIdentity ambiguous = new(rendering, "P:Rendering.Helper.Name");

		AnalysisException exception = await Assert.ThrowsAsync<AnalysisException>(() => FindAsync(_sample, ambiguous));
		ReferencesResult result = await FindAsync(_sample, ambiguous with { SourceFile = "Rendering/FileLocalB.cs" });

		Assert.Contains("Rendering/FileLocalA.cs, Rendering/FileLocalB.cs", exception.Message);
		Assert.Equal("Rendering/FileLocalB.cs", result.Symbol.SourceFile);
		Assert.Equal(
			ambiguous with { DocumentationId = "M:Rendering.Helper.ToString", SourceFile = "Rendering/FileLocalB.cs" },
			Assert.Single(GetIdentities(result)));
	}

	[Fact]
	public async Task No_load_problems_does_not_mean_that_the_solution_compiles()
	{
		Project broken = _loaded.Solution.Projects.Single(static project => project.Name == "Broken");
		Compilation? compilation = await broken.GetCompilationAsync(TestContext.Current.CancellationToken);

		Assert.Empty(_loaded.Problems);
		Assert.Contains(
			compilation!.GetDiagnostics(TestContext.Current.CancellationToken),
			static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
	}

	[Fact]
	public async Task Unresolved_uses_are_only_looked_for_on_request()
	{
		ReferencesResult without = await this.FindAsync("M:Library.Bell.Ring");
		ReferencesResult with = await this.FindAsync("M:Library.Bell.Ring", includeUnresolved: true);

		Assert.Null(without.Unresolved);
		Assert.Null(without.TotalUnresolved);
		Assert.Equivalent(without.Projects, with.Projects, strict: true);

		// Loading doesn't report a problem, because the only errors are in method bodies.
		Assert.Equal(0, with.LoadProblemCount);
		Assert.Equal(
			["Gaps.cs:11 NotFound: found.Ring();", "Gaps.cs:15 Dynamic: late.Ring();"],
			with.Unresolved!.SelectMany(static file => file.Uses.Select(use =>
				$"{Path.GetFileName(file.File)}:{use.Line} {use.Reason}: {use.Text}")));
		Assert.Equal(2, with.TotalUnresolved);
	}

	[Fact]
	public async Task Unresolved_uses_are_unknown_for_a_member_that_code_uses_without_a_name()
	{
		ReferencesResult result = await this.FindAsync(
			"M:Library.Bell.op_Addition(Library.Bell,Library.Bell)",
			includeUnresolved: true);

		Assert.Null(result.Unresolved);
	}

	[Fact]
	public async Task Unresolved_uses_are_found_however_the_source_spells_the_name()
	{
		ReferencesResult result = await this.FindAsync("P:Library.Bell.Volume", includeUnresolved: true);

		Assert.Equal(
			[
				"6:42 /// <summary>Is like <see cref=\"Missing.Volume\"/>, which is also <see cref=\"Missing.Vol&#117;me\"/>.</summary>",
				"6:86 /// <summary>Is like <see cref=\"Missing.Volume\"/>, which is also <see cref=\"Missing.Vol&#117;me\"/>.</summary>",
				"12:9 found.Volume = 1;",
				"13:9 found.@Volume = 2;",
				"14:9 found.Vol\\u0075me = 3;",
				"15:9 found.\\U00000056ol\\u0075me = 4;",
				"16:9 found.Vol\\u200Dume = 5;",
			],
			Assert.Single(result.Unresolved!, static file => file.File == "Broken/Spellings.cs").Uses
				.Select(static use => $"{use.Line}:{use.Column} {use.Text}"));
	}

	[Theory]
	[InlineData(
		"Broken/CharacterReferences.cs",
		"8:42 NotFound: /// <summary>Is like <see cref=\"Missing.Vol&#117;me\"/>.</summary>",
		"9:47 NotFound: /// <remarks>Is also like <see cref=\"Missing.&#x56;olume\"/>.</remarks>")]
	[InlineData(
		"Broken/Escapes.cs",
		"13:9 NotFound: found.Vol\\u0075me = 1;",
		"14:9 NotFound: found.\\U00000056olume = 2;",
		"18:8 Dynamic: late.Volum\\u0065 = 4;")]
	[InlineData(
		"Broken/Invisible.cs",
		"10:9 NotFound: found.Vol\u200Dume = 1;",
		"11:9 NotFound: found.Vol\\u200Dume = 2;")]
	public async Task Unresolved_uses_are_found_in_a_file_that_never_contains_the_plain_name(string file, params string[] expected)
	{
		string source = await File.ReadAllTextAsync(
			Path.Combine(Path.GetDirectoryName(FixtureSolutions.Reference)!, file),
			TestContext.Current.CancellationToken);

		// The plain name leads the search to the file, even if it is only in a comment, which would hide what this tests.
		Assert.DoesNotContain("Volume", source, StringComparison.Ordinal);

		ReferencesResult result = await this.FindAsync("P:Library.Bell.Volume", includeUnresolved: true);

		Assert.Equal(
			expected,
			result.Unresolved!
				.Where(unresolved => unresolved.File == file)
				.SelectMany(static unresolved => unresolved.Uses)
				.Select(static use => $"{use.Line}:{use.Column} {use.Reason}: {use.Text}"));
	}

	[Fact]
	public async Task Unresolved_uses_are_found_at_the_end_of_a_large_file()
	{
		CancellationToken cancellationToken = TestContext.Current.CancellationToken;
		string solutionPath = await FixtureSolutions.CopyAsync(FixtureSolutions.Reference, "LargeFile", cancellationToken);
		string file = Path.Combine(Path.GetDirectoryName(solutionPath)!, "Broken", "Spellings.cs");

		// Roslyn doesn't keep the text of a file in one string from 40,960 characters on, so those are read in another way.
		string source = $"// {new string('-', 50_000)}\n{await File.ReadAllTextAsync(file, cancellationToken)}";
		await File.WriteAllTextAsync(file, source, cancellationToken);

		using LoadedSolution loaded = await LoadedSolution.LoadAsync(solutionPath, cancellationToken);
		SymbolIdentity volume = new(s_library, "P:Library.Bell.Volume");
		ReferencesResult large = await FindAsync(loaded, volume, includeUnresolved: true);
		ReferencesResult normal = await FindAsync(_loaded, volume, includeUnresolved: true);

		Assert.Equal(7, normal.Unresolved!.Single(static file => file.File == "Broken/Spellings.cs").Uses.Count);
		Assert.Equal(Describe(normal, addedLines: 1), Describe(large, addedLines: 0));

		static IEnumerable<string> Describe(ReferencesResult result, int addedLines)
		{
			return result.Unresolved!.Single(static file => file.File == "Broken/Spellings.cs").Uses
				.Select(use => $"{use.Line + addedLines}:{use.Column} {use.Reason}: {use.Text}");
		}
	}

	[Theory]
	[InlineData("P:Broken.Gauge.Speed", "16:8 _ = 2Speed;", "17:15 _ = \"text\"u8Speed;", "18:11 _ = \\u12Speed;")]
	[InlineData("P:Broken.Gauge.u8u", "19:15 _ = \"text\"u8u8u;")]
	public async Task Unresolved_uses_are_found_directly_after_something_that_is_not_part_of_the_name(
		string documentationId,
		params string[] expected)
	{
		using LoadedSolution loaded = await LoadedSolution.LoadAsync(
			FixtureSolutions.Incomplete,
			TestContext.Current.CancellationToken);

		ReferencesResult result = await FindAsync(
			loaded,
			new SymbolIdentity(new ProjectIdentity("Broken/Broken.csproj", "net11.0"), documentationId),
			includeUnresolved: true);

		Assert.Equal(
			expected,
			Assert.Single(result.Unresolved!).Uses.Select(static use => $"{use.Line}:{use.Column} {use.Text}"));
	}

	[Fact]
	public async Task An_extension_block_has_no_unresolved_uses_because_it_has_no_name()
	{
		Project library = _loaded.Solution.Projects.Single(static project => project.Name == "Library");
		Compilation? compilation = await library.GetCompilationAsync(TestContext.Current.CancellationToken);
		INamedTypeSymbol block = compilation!.GetTypeByMetadataName("Library.BellExtensions")!
			.GetTypeMembers()
			.Single(static type => type.TypeKind == TypeKind.Extension);

		ReferencesResult result = await this.FindAsync(block.GetDocumentationCommentId()!, includeUnresolved: true);

		Assert.Equal(0, result.TotalUnresolved);
		Assert.Empty(result.Unresolved!);
	}

	[Fact]
	public async Task The_limit_applies_to_references_and_unresolved_uses_but_not_to_the_totals()
	{
		ReferencesResult result = await SolutionQueries.FindReferencesAsync(
			_loaded,
			new SymbolIdentity(s_library, "M:Library.Bell.Ring"),
			maxResults: 1,
			includeUnresolved: true,
			TestContext.Current.CancellationToken);

		Assert.Single(GetReferences(result));
		Assert.Equal(8, result.TotalReferences);
		Assert.Single(Assert.Single(result.Unresolved!).Uses);
		Assert.Equal(2, result.TotalUnresolved);
	}

	[Theory]
	[InlineData("M:Library.Bell.Ring")]
	[InlineData("F:App.Gadget.Count")]
	public async Task The_order_in_which_Roslyn_finds_references_does_not_matter(string documentationId)
	{
		SymbolIdentity id = new(documentationId.StartsWith("M:Library", StringComparison.Ordinal) ? s_library : s_app, documentationId);
		int total = (await FindAsync(_loaded, id)).TotalReferences;
		Random random = new(Seed: 4242);
		RoslynInternals internals = new()
		{
			MemberReferencesAccessor = async (member, solution, cancellationToken) =>
			{
				ImmutableArray<ReferencedSymbol> groups =
					await RoslynInternals.Default.MemberReferencesAccessor(member, solution, cancellationToken);
				foreach (ReferencedSymbol group in groups)
				{
					// The search made this array for its caller only, so nothing else sees the change.
					random.Shuffle(ImmutableCollectionsMarshal.AsArray(group.Locations.ToImmutableArray())!);
				}

				// Everything is there twice, so half of it has to be left out again.
				return [.. groups, .. groups];
			},
		};

		Assert.True(total > 4, $"Only {total} references were found.");
		foreach (int maxResults in Enumerable.Range(1, total + 1).Concat([(int.MaxValue / 2) + 1, int.MaxValue]))
		{
			ReferencesResult expected = await SolutionQueries.FindReferencesAsync(
				_loaded,
				id,
				maxResults,
				includeUnresolved: false,
				TestContext.Current.CancellationToken);
			ReferencesResult actual = await SolutionQueries.FindReferencesAsync(
				_loaded,
				internals,
				id,
				maxResults,
				includeUnresolved: false,
				TestContext.Current.CancellationToken);

			Assert.Equal(total, actual.TotalReferences);
			Assert.Equal(Math.Min(total, maxResults), GetReferences(actual).Count());
			Assert.Equal(GetReferences(expected), GetReferences(actual));
		}
	}

	[Theory]
	[InlineData(1, true)]
	[InlineData(2, true)]
	[InlineData(3, true)]
	[InlineData(1, false)]
	[InlineData(2, false)]
	[InlineData(3, false)]
	public async Task A_certain_reference_is_kept_whether_it_is_found_long_after_or_before_an_uncertain_one(int maxResults, bool isLast)
	{
		// With a parameter, the method fits the call in Gaps.cs. That file itself doesn't change, so the place is the same.
		Document alarms = _loaded.Solution.Projects.Single(static project => project.Name == "Library")
			.Documents.Single(static document => document.Name == "Alarms.cs");
		string text = (await alarms.GetTextAsync(TestContext.Current.CancellationToken)).ToString();
		Project repaired = alarms.WithText(SourceText.From(text.Replace("void Ring()", "void Ring(string how = \"\")"))).Project;
		Compilation? compilation = await repaired.GetCompilationAsync(TestContext.Current.CancellationToken);
		ISymbol repairedMember = compilation!.GetTypeByMetadataName("Library.Bell")!.GetMembers("Ring").Single();
		RoslynInternals internals = new()
		{
			MemberReferencesAccessor = async (member, solution, cancellationToken) =>
			{
				ReferencedSymbol group = await FindGroupAsync(member, solution, cancellationToken);
				ReferenceLocation[] found = ImmutableCollectionsMarshal.AsArray(group.Locations.ToImmutableArray())!;
				ReferenceLocation uncertain = found.Single(static location => location.Document.Name == "Gaps.cs");
				ReferenceLocation certain = (await FindGroupAsync(repairedMember, repaired.Solution, cancellationToken)).Locations
					.Single(static location => location.Document.Name == "Gaps.cs");
				ReferenceLocation[] later = [.. found.Where(static location => location.Document.Project.Name == "Library")];

				Assert.True(uncertain.IsCandidateLocation);
				Assert.False(certain.IsCandidateLocation);
				Assert.Same(uncertain.Location.SourceTree, certain.Location.SourceTree);
				Assert.Equal(uncertain.Location.SourceSpan, certain.Location.SourceSpan);
				Assert.Equal(3, later.Length);

				// There are more of these than the search holds on to, so it has to choose between them before the last one.
				ReferenceLocation[] order = isLast
					? [uncertain, .. later, .. later, certain]
					: [certain, .. later, .. later, uncertain];
				order.CopyTo(found, 0);

				return [group];
			},
		};

		ReferencesResult result = await SolutionQueries.FindReferencesAsync(
			_loaded,
			internals,
			new SymbolIdentity(s_library, "M:Library.Bell.Ring"),
			maxResults,
			includeUnresolved: false,
			TestContext.Current.CancellationToken);

		Assert.Equal(4, result.TotalReferences);
		Assert.Equal(
			new[] { "Gaps.cs:12", "Alarms.cs:37", "Alarms.cs:63" }.Take(maxResults),
			Describe(result).Select(static reference => reference.Split(" in ")[0]));

		static async Task<ReferencedSymbol> FindGroupAsync(ISymbol member, Solution solution, CancellationToken cancellationToken)
		{
			return (await RoslynInternals.Default.MemberReferencesAccessor(member, solution, cancellationToken))
				.Single(group => SymbolEqualityComparer.Default.Equals(group.Definition, member));
		}
	}

	[Fact]
	public async Task References_in_a_file_that_a_project_lists_twice_are_found_in_both_documents()
	{
		await FixtureSolutions.RestoreAsync(FixtureSolutions.RepeatedSource, TestContext.Current.CancellationToken);
		using LoadedSolution loaded = await LoadedSolution.LoadAsync(
			FixtureSolutions.RepeatedSource,
			TestContext.Current.CancellationToken);
		SymbolIdentity id = new(new ProjectIdentity("Twice/Twice.csproj", "net11.0"), "F:Twice.Names.Text");
		Random random = new(Seed: 4242);
		RoslynInternals shuffled = new()
		{
			MemberReferencesAccessor = async (member, solution, cancellationToken) =>
			{
				ImmutableArray<ReferencedSymbol> groups =
					await RoslynInternals.Default.MemberReferencesAccessor(member, solution, cancellationToken);
				foreach (ReferencedSymbol group in groups)
				{
					random.Shuffle(ImmutableCollectionsMarshal.AsArray(group.Locations.ToImmutableArray())!);
				}

				// Repetitions within one document are left out, but not those between the two documents.
				return [.. groups, .. groups];
			},
		};

		Assert.Equal(2, loaded.Solution.Projects.Single().Documents.Count(static document => document.Name == "Uses.cs"));
		foreach (RoslynInternals internals in new[] { RoslynInternals.Default, shuffled, shuffled, shuffled })
		{
			foreach (int maxResults in new[] { 1, 2, 3, 4, 5, int.MaxValue })
			{
				ReferencesResult result = await SolutionQueries.FindReferencesAsync(
					loaded,
					internals,
					id,
					maxResults,
					includeUnresolved: false,
					TestContext.Current.CancellationToken);

				// The references are in order of position, not one document after the other, and the file is only there once.
				FileReferences file = Assert.Single(Assert.Single(result.Projects).Files);
				Assert.Equal("Twice/Uses.cs", file.File);
				Assert.Equal(
					new[] { (4, 15), (4, 15), (5, 32), (5, 32) }.Take(maxResults),
					Assert.Single(file.Containers).References.Select(static reference => (reference.Line, reference.Column)));
				Assert.Equal(4, result.TotalReferences);
			}
		}
	}

	[Fact]
	public async Task References_stay_within_the_target_framework_of_the_symbol()
	{
		ProjectIdentity net10 = new("Shapes/Shapes.csproj", "net10.0");
		ProjectIdentity net11 = new("Shapes/Shapes.csproj", "net11.0");

		ReferencesResult area10 = await FindAsync(_sample, new SymbolIdentity(net10, "P:Shapes.IShape.Area"));
		ReferencesResult area11 = await FindAsync(_sample, new SymbolIdentity(net11, "P:Shapes.IShape.Area"));
		ReferencesResult shape10 = await FindAsync(_sample, new SymbolIdentity(net10, "T:Shapes.IShape"));

		// Only the net11.0 build of the project is referenced by another project, which is the only one to use the property.
		Assert.Empty(area10.Projects);
		Assert.Equal(3, area11.TotalReferences);
		Assert.Equal("Rendering/Rendering.csproj", Assert.Single(area11.Projects).Project.Path);
		Assert.Equal(net10, Assert.Single(shape10.Projects).Project);
		Assert.Equal(net10, Assert.Single(area10.RelatedMembers!).Project);
	}

	[Fact]
	public async Task References_in_source_generated_files_are_marked()
	{
		TypeSearchResult types = await SolutionQueries.FindTypesAsync(
			_sample,
			"UpperCase",
			exactOnly: false,
			maxResults: 1,
			TestContext.Current.CancellationToken);

		ReferencesResult result = await FindAsync(_sample, Assert.Single(types.Types).Id);

		Assert.NotEmpty(result.Projects);
		Assert.All(result.Projects.SelectMany(static project => project.Files), static file => Assert.True(file.IsSourceGenerated));
		Assert.All(GetReferences(result), static reference => Assert.NotEmpty(reference.Text));
	}

	[Fact]
	public async Task The_public_search_gives_the_same_answers_and_the_result_says_that_it_was_used()
	{
		RoslynInternals internals = new()
		{
			MemberReferencesAccessor = BrokenRoslyn.Create(RoslynChange.LostMember).MemberReferencesAccessor,
		};

		int compared = 0;
		foreach (LoadedSolution loaded in new[] { _loaded, _sample })
		{
			foreach (SymbolIdentity member in await GetMembersAsync(loaded))
			{
				ReferencesResult expected = await FindAsync(loaded, member);
				ReferencesResult actual = await FindAsync(loaded, member, internals);

				string limitation = Assert.Single(actual.Limitations!);
				Assert.Contains("slower search, which finds the same ones", limitation);
				Assert.Contains("get_LostMember", limitation);
				Assert.Equal(ToJson(expected), ToJson(actual with { Limitations = null }));
				compared++;
			}
		}

		Assert.True(compared > 80, $"Only {compared} members were compared.");

		static string ToJson(ReferencesResult result)
		{
			return JsonSerializer.Serialize(result, SolutionTools.SerializerOptions);
		}
	}

	[Theory]
	[InlineData(RoslynChange.LostMember, "get_LostMember")]
	[InlineData(RoslynChange.LostType, "Microsoft.CodeAnalysis.LostType")]
	[InlineData(RoslynChange.StructType, "ValueTypes are not supported")]
	public async Task Usage_is_unknown_when_Roslyn_does_not_say_whether_code_changes_a_member(RoslynChange change, string cause)
	{
		SymbolIdentity count = new(s_app, "F:App.Gadget.Count");
		ReferencesResult expected = await FindAsync(_loaded, count);
		ReferencesResult actual = await FindAsync(_loaded, count, BrokenRoslyn.Create(change));

		// What the syntax alone shows is still known. The rest is never presented as something that it might not be.
		Assert.Equal(
			GetReferences(expected).Select(static reference =>
				reference.Usage is ReferenceUsage.Read or ReferenceUsage.Write or ReferenceUsage.ReadWrite
					? reference with { Usage = ReferenceUsage.Unknown }
					: reference),
			GetReferences(actual));
		Assert.Contains(GetReferences(actual), static reference => reference.Usage == ReferenceUsage.NameOf);

		Assert.Equal(2, actual.Limitations!.Count);
		Assert.All(actual.Limitations, limitation => Assert.Contains(cause, limitation));
		Assert.Single(actual.Limitations, static limitation => limitation.Contains("usage of those references is Unknown"));
	}

	[Theory]
	[InlineData("M:App.Gadget.Raise")]
	[InlineData("T:App.Gadget")]
	public async Task Usage_that_does_not_depend_on_changes_has_no_limitation(string documentationId)
	{
		SymbolIdentity id = new(s_app, documentationId);
		RoslynInternals internals = new()
		{
			IsWrittenToAccessor = BrokenRoslyn.Create(RoslynChange.LostMember).IsWrittenToAccessor,
		};

		ReferencesResult result = await FindAsync(_loaded, id, internals);

		Assert.Null(result.Limitations);
		Assert.Equal(GetReferences(await FindAsync(_loaded, id)), GetReferences(result));
	}

	[Theory]
	[InlineData("M:Library.Bell.Missing")]
	[InlineData("M:Library.Phone.Ring(System.Int32)")]
	[InlineData("M:Library.Siren.Dispose")]
	[InlineData("M:System.Object.ToString")]
	[InlineData("Ring")]
	[InlineData("(")]
	[InlineData("")]
	public async Task An_id_that_the_project_does_not_declare_is_an_error(string documentationId)
	{
		AnalysisException exception = await Assert.ThrowsAsync<AnalysisException>(() => this.FindAsync(documentationId));

		Assert.Contains("doesn't declare a", exception.Message);
		Assert.Contains($"member with the ID '{documentationId}'", exception.Message);
	}

	private static string[] Describe(ReferencesResult result)
	{
		return [..
			from project in result.Projects
			from file in project.Files
			from container in file.Containers
			from reference in container.References
			let flags = (reference.IsImplicit ? " (implicit)" : "") + (reference.IsCandidate ? " (candidate)" : "")
			select $"{Path.GetFileName(file.File)}:{reference.Line}{flags} in {container.DocumentationId ?? "nothing"}"];
	}

	private static async Task<ReferencesResult> FindAsync(
		LoadedSolution loaded,
		SymbolIdentity symbolId,
		bool includeUnresolved = false)
	{
		ReferencesResult result = await SolutionQueries.FindReferencesAsync(
			loaded,
			symbolId,
			maxResults: 50,
			includeUnresolved,
			TestContext.Current.CancellationToken);

		// The other tests are about what SymNet does when it is compatible with Roslyn.
		Assert.Null(result.Limitations);

		return result;
	}

	private static Task<ReferencesResult> FindAsync(LoadedSolution loaded, SymbolIdentity symbolId, RoslynInternals internals)
	{
		return SolutionQueries.FindReferencesAsync(
			loaded,
			internals,
			symbolId,
			maxResults: 50,
			includeUnresolved: false,
			TestContext.Current.CancellationToken);
	}

	/// <summary>
	/// Builds the identities of everything in the solution that a result mentions, the way a client has to.
	/// </summary>
	private static SymbolIdentity[] GetIdentities(ReferencesResult result)
	{
		return [
			.. from project in result.Projects
			   from file in project.Files
			   from container in file.Containers
			   where container.DocumentationId is not null
			   select new SymbolIdentity(project.Project, container.DocumentationId!, container.SourceFile),
			.. from related in result.RelatedMembers ?? []
			   where related.Project is not null
			   from documentationId in related.DocumentationIds
			   select new SymbolIdentity(related.Project!, documentationId, related.SourceFile)];
	}

	/// <summary>
	/// Gets the identities of the members of every type in a solution, except for types that are local to a file.
	/// </summary>
	private static async Task<SymbolIdentity[]> GetMembersAsync(LoadedSolution loaded)
	{
		List<SymbolIdentity> members = [];
		foreach (Project project in loaded.Solution.Projects)
		{
			Compilation? compilation = await project.GetCompilationAsync(TestContext.Current.CancellationToken);
			foreach (INamedTypeSymbol type in compilation!.GetSymbolsWithName(static _ => true, SymbolFilter.Type)
				.OfType<INamedTypeSymbol>()
				.Where(static type => !type.IsFileLocal && type.ContainingType is null))
			{
				SymbolIdentity id = new(loaded.GetIdentity(project), type.GetDocumentationCommentId()!);
				TypeMembersResult result = await SolutionQueries.GetTypeMembersAsync(loaded, id, TestContext.Current.CancellationToken);
				members.AddRange(result.Members
					.Select(static member => member.DocumentationId)
					.OfType<string>()
					.Where(static memberId => !memberId.StartsWith("T:", StringComparison.Ordinal))
					.Select(memberId => id with { DocumentationId = memberId }));
			}
		}

		return [.. members];
	}

	private static IEnumerable<ReferenceSummary> GetReferences(ReferencesResult result)
	{
		return result.Projects
			.SelectMany(static project => project.Files)
			.SelectMany(static file => file.Containers)
			.SelectMany(static container => container.References);
	}

	private Task<ReferencesResult> FindAsync(string documentationId, bool includeUnresolved = false)
	{
		ProjectIdentity project = documentationId.Contains(":App.") ? s_app : s_library;

		return FindAsync(_loaded, new SymbolIdentity(project, documentationId), includeUnresolved);
	}

	/// <summary>
	/// Gets the ID of an extension member, which contains text that the compiler makes up.
	/// </summary>
	private async Task<string> GetExtensionMemberIdAsync()
	{
		TypeMembersResult members = await SolutionQueries.GetTypeMembersAsync(
			_loaded,
			new SymbolIdentity(s_library, "T:Library.BellExtensions"),
			TestContext.Current.CancellationToken);

		return Assert.Single(members.Members).DocumentationId!;
	}

	/// <summary>
	/// Represents the reference solution, restored and loaded once for this class.
	/// </summary>
	public sealed class LoadedReferences : IAsyncLifetime
	{
		private LoadedSolution? _loaded;

		public LoadedSolution Loaded => _loaded ?? throw new InvalidOperationException("The fixture isn't initialized.");

		public async ValueTask InitializeAsync()
		{
			await FixtureSolutions.RestoreAsync(FixtureSolutions.Reference, TestContext.Current.CancellationToken);
			_loaded = await LoadedSolution.LoadAsync(FixtureSolutions.Reference, TestContext.Current.CancellationToken);
		}

		public ValueTask DisposeAsync()
		{
			_loaded?.Dispose();

			return ValueTask.CompletedTask;
		}
	}
}
