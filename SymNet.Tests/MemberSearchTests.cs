using SymNet.Analysis;

namespace SymNet.Tests;

public sealed class MemberSearchTests : IClassFixture<MemberSearchTests.LoadedMembers>
{
	private static readonly ProjectIdentity s_broken = new("Broken/Broken.csproj", "net11.0");
	private static readonly ProjectIdentity s_legacy = new("Legacy/Shapes.csproj", "net10.0");
	private static readonly ProjectIdentity s_members = new("Members/Members.csproj", "net11.0");
	private static readonly ProjectIdentity s_rendering = new("Rendering/Rendering.csproj", "net11.0");
	private static readonly ProjectIdentity s_shapesNet10 = new("Shapes/Shapes.csproj", "net10.0");
	private static readonly ProjectIdentity s_shapesNet11 = new("Shapes/Shapes.csproj", "net11.0");

	private readonly LoadedSolution _loaded;
	private readonly LoadedSolution _sample;

	private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

	public MemberSearchTests(LoadedMembers members, SampleSolutionFixture sample)
	{
		_loaded = members.Loaded;
		_sample = sample.Loaded;
	}

	[Fact]
	public async Task Members_of_unrelated_types_are_found_by_name_with_exact_matches_first()
	{
		MemberSearchResult result = await FindAsync(_loaded, "reset");

		// The two extension members differ only in their block, whose place depends on text that the compiler makes up.
		Assert.Equal(
			[
				"Members.Alarm<T>: Event public event System.Action? Reset",
				"Members.Alarm<T>.Part: Property public bool Reset { get; set; }",
				"Members.Command: Field Reset = 1",
				"Members.Counter: Method public void Reset()",
				"Members.Counter: Method public void Reset(int start)",
				"Members.Counter: Method public void Reset<T>(System.Collections.Generic.List<T> starts)",
				"Members.IResettable<T>: Method void Reset()",
				"Members.Reading: Property public int Reset { get; init; }",
				"Members.ResetExtensions: Method public void Reset(string reason)",
				"Members.ResetExtensions: Method public void Reset(string reason)",
				"Members.ResetExtensions: Method public static void Reset(this Members.Timer timer)",
				"Members.Timer: ExplicitInterfaceImplementation private void Members.IResettable<Members.Timer>.Reset()",
				"Members.ResetExtensions: Property public bool IsReset { get; }",
				"Members.Counter: Method public void ResetAll()",
			],
			result.Members.Select(static member => $"{member.ContainingType}: {member.Kind} {member.Signature}"));
		Assert.Equal(14, result.TotalMatches);
		Assert.Equal(12, result.TotalExactMatches);
		Assert.All(result.Members, static member => Assert.Equal(s_members, member.Id.Project));
		Assert.Equal(result.Members.Count, result.Members.Select(static member => member.Id).Distinct().Count());
	}

	[Fact]
	public async Task A_search_without_an_exact_match_says_so()
	{
		MemberSearchResult result = await FindAsync(_loaded, "ResetA");

		Assert.Equal("public void ResetAll()", Assert.Single(result.Members).Signature);
		Assert.Equal(1, result.TotalMatches);
		Assert.Equal(0, result.TotalExactMatches);
	}

	[Theory]
	[InlineData(MemberKind.Constructor, "Counter", "StaticConstructor", "Constructor", "Constructor")]
	[InlineData(MemberKind.Event, "Done", "Event", "Event")]
	[InlineData(MemberKind.Field, "Reset", "Field")]
	[InlineData(MemberKind.Method, "Counter", "Destructor")]
	[InlineData(MemberKind.Method, "ResetAll", "Method")]
	[InlineData(MemberKind.Operator, "op_Explicit", "Conversion", "Conversion", "ExplicitInterfaceImplementation")]
	[InlineData(MemberKind.Operator, "op_Multiply", "UserDefinedOperator", "ExplicitInterfaceImplementation")]
	[InlineData(MemberKind.Property, "Item", "Property", "Property", "Property", "Property")]
	[InlineData(MemberKind.Event, "Counter")]
	public async Task A_search_can_be_limited_to_a_kind_of_member(MemberKind kind, string name, params string[] expectedKinds)
	{
		MemberSearchResult result = await FindAsync(_loaded, name, kind);

		Assert.Equal(expectedKinds, result.Members.Select(static member => member.Kind));
		Assert.Equal(expectedKinds.Length, result.TotalMatches);
	}

	[Fact]
	public async Task Every_member_has_exactly_one_kind()
	{
		foreach (LoadedSolution loaded in new[] { _loaded, _sample })
		{
			MemberSearchResult all = await FindAsync(loaded, "e");
			HashSet<SymbolIdentity> found = [];
			int total = 0;
			foreach (MemberKind kind in Enum.GetValues<MemberKind>())
			{
				MemberSearchResult some = await FindAsync(loaded, "e", kind);
				total += some.TotalMatches;
				found.UnionWith(some.Members.Select(static member => member.Id));
			}

			Assert.Equal(all.TotalMatches, total);
			Assert.Equal(all.Members.Select(static member => member.Id).ToHashSet(), found);
		}
	}

	[Theory]
	[InlineData("Counter", 4, "Counter.cs:6", "Counter.cs:10", "Counter.cs:14", "Counter.cs:18")]
	[InlineData("this", 4, "Counter.cs:22", "Counter.cs:24", "Timer.cs:10", "Timer.cs:30")]
	[InlineData("this[]", 4, "Counter.cs:22", "Counter.cs:24", "Timer.cs:10", "Timer.cs:30")]
	[InlineData("item", 4, "Counter.cs:22", "Counter.cs:24", "Timer.cs:10", "Timer.cs:30")]
	[InlineData("+", 3, "Counter.cs:44", "Counter.cs:46", "Counter.cs:42")]
	[InlineData("operator +", 2, "Counter.cs:44", "Counter.cs:42")]
	[InlineData("operator checked +", 1, "Counter.cs:46")]
	[InlineData("op_Addition", 1, "Counter.cs:44")]
	[InlineData("explicit operator", 3, "Counter.cs:50", "Timer.cs:16", "Timer.cs:38", "Counter.cs:52")]
	[InlineData("implicit", 1, "Counter.cs:48")]
	[InlineData("-", 1, "Resets.cs:41")]
	[InlineData("*", 2, "Timer.cs:14", "Timer.cs:36")]
	public async Task Members_without_a_simple_name_of_their_own_are_found_the_way_source_writes_them(
		string name,
		int expectedExactMatches,
		params string[] expectedLocations)
	{
		MemberSearchResult result = await FindAsync(_loaded, name);

		Assert.Equal(expectedLocations, result.Members.Select(static member => Locate(member)));
		Assert.Equal(expectedExactMatches, result.TotalExactMatches);
	}

	[Theory]
	[InlineData("IResettable")]
	[InlineData("Members")]
	[InlineData("Reset(int)")]
	[InlineData("Counter.Reset")]
	[InlineData("RstAll")]
	public async Task Only_the_name_itself_is_searched_and_never_approximately(string name)
	{
		MemberSearchResult result = await FindAsync(_loaded, name);

		Assert.Empty(result.Members);
		Assert.Equal(0, result.TotalMatches);
	}

	[Theory]
	[InlineData("EqualityContract")]
	[InlineData("PrintMembers")]
	[InlineData("get_")]
	[InlineData("add_")]
	[InlineData("Invoke")]
	[InlineData("Part")]
	public async Task Members_that_the_compiler_adds_accessors_and_nested_types_are_not_found(string name)
	{
		Assert.Equal(0, (await FindAsync(_loaded, name)).TotalMatches);
	}

	[Fact]
	public async Task Extension_members_name_their_block_and_the_type_around_it()
	{
		MemberSearchResult result = await FindAsync(_loaded, "Reset", MemberKind.Method);

		MemberMatch[] extensions = [.. result.Members.Where(static member => member.ContainingType == "Members.ResetExtensions")];
		Assert.Equal(
			[
				"Members.ResetExtensions.extension(Members.Counter)",
				"Members.ResetExtensions.extension<T>(System.Collections.Generic.List<T>)",
				"none",
			],
			extensions.Select(static member => member.ExtensionBlock ?? "none").Order(StringComparer.Ordinal));
		Assert.All(
			result.Members.Except(extensions),
			static member => Assert.Null(member.ExtensionBlock));
	}

	[Fact]
	public async Task Projects_and_target_frameworks_are_kept_apart()
	{
		MemberSearchResult describe = await FindAsync(_sample, "Describe");
		MemberSearchResult legacy = await FindAsync(_sample, "LegacyId");

		Assert.Equal(
			[
				("M:Shapes.Circle.Describe", s_shapesNet10),
				("M:Shapes.Circle.Describe", s_shapesNet11),
				("M:Shapes.Circle.Describe(System.String)", s_shapesNet10),
				("M:Shapes.Circle.Describe(System.String)", s_shapesNet11),
				("M:Shapes.Hexagon.Describe", s_shapesNet11),
				("M:Shapes.IShape.Describe", s_shapesNet11),
				("M:Shapes.Square.Describe", s_shapesNet10),
				("M:Shapes.Square.Describe", s_shapesNet11),
			],
			describe.Members.Select(static member => (member.Id.DocumentationId, member.Id.Project)));
		Assert.Equal(
			[("P:Shapes.Circle.LegacyId", s_legacy), ("P:Shapes.IShape.LegacyId", s_legacy)],
			legacy.Members.Select(static member => (member.Id.DocumentationId, member.Id.Project)));
	}

	[Fact]
	public async Task Members_of_file_local_types_with_the_same_id_are_told_apart_by_their_source_file()
	{
		MemberSearchResult result = await FindAsync(_sample, "Name");

		MemberMatch[] helpers = [.. result.Members.Where(static member => member.ContainingType == "Rendering.Helper")];
		Assert.Equal(
			[
				new SymbolIdentity(s_rendering, "P:Rendering.Helper.Name", "Rendering/FileLocalA.cs"),
				new SymbolIdentity(s_rendering, "P:Rendering.Helper.Name", "Rendering/FileLocalB.cs"),
			],
			helpers.Select(static member => member.Id));
		foreach (MemberMatch helper in helpers)
		{
			ReferencesResult references = await FindReferencesAsync(_sample, helper.Id);

			Assert.Equal(1, references.TotalReferences);
			Assert.Equal(helper.Id.SourceFile, Assert.Single(Assert.Single(references.Projects).Files).File);
		}
	}

	[Fact]
	public async Task Source_generated_members_are_found_and_marked()
	{
		MemberSearchResult partial = await FindAsync(_sample, "UpperCase", MemberKind.Method);
		MemberSearchResult generated = await FindAsync(_sample, "s_defaultTimeout");

		// The generator implements this one, but its declaration is in a file that isn't generated.
		Assert.Equal(
			[false, true],
			Assert.Single(partial.Members).Locations.Select(static location => location.IsSourceGenerated));

		MemberMatch field = Assert.Single(generated.Members);
		Assert.True(Assert.Single(field.Locations).IsSourceGenerated);
		Assert.Equal(field.Locations[0].File, field.Id.SourceFile);
		Assert.True((await FindReferencesAsync(_sample, field.Id)).TotalReferences > 0);
	}

	[Theory]
	[InlineData("counter.Reset();", "public void Reset()")]
	[InlineData("counter.Reset(1);", "public void Reset(int start)")]
	[InlineData("counter.Reset(list);", "public void Reset<T>(System.Collections.Generic.List<T> starts)")]
	[InlineData("timer.Reset();", "public static void Reset(this Members.Timer timer)")]
	[InlineData("counter.Reset(\"reason\");", "public void Reset(string reason)", "Members.ResetExtensions.extension(Members.Counter)")]
	[InlineData("list.Reset(\"reason\");", "public void Reset(string reason)", "Members.ResetExtensions.extension<T>(System.Collections.Generic.List<T>)")]
	[InlineData("_ = Command.Reset;", "Reset = 1")]
	[InlineData("_ = new Counter(2);", "public Counter(int start)", null, "Counter")]
	[InlineData("_ = counter[0];", "public int this[int index] { get; }", null, "this")]
	[InlineData("_ = counter[\"name\"];", "public int this[string name] { get; }", null, "this")]
	[InlineData("_ = +counter;", "public static Members.Counter operator +(Members.Counter value)", null, "+")]
	[InlineData("_ = checked(counter + counter);", "public static Members.Counter operator checked +(Members.Counter left, Members.Counter right)", null, "+")]
	[InlineData("_ = list - list;", "public static System.Collections.Generic.List<T> operator -(System.Collections.Generic.List<T> left, System.Collections.Generic.List<T> right)", "Members.ResetExtensions.extension<T>(System.Collections.Generic.List<T>)", "-")]
	public async Task The_id_of_an_overload_finds_only_its_own_references(
		string expectedUse,
		string signature,
		string? extensionBlock = null,
		string name = "Reset")
	{
		MemberSearchResult result = await FindAsync(_loaded, name);
		MemberMatch match = Assert.Single(
			result.Members,
			member => member.Signature == signature && member.ExtensionBlock == extensionBlock);

		ReferencesResult references = await FindReferencesAsync(_loaded, match.Id);

		Assert.Equal(
			[expectedUse],
			references.Projects
				.SelectMany(static project => project.Files)
				.SelectMany(static file => file.Containers)
				.SelectMany(static container => container.References)
				.Select(static reference => reference.Text));
	}

	[Fact]
	public async Task Members_are_the_ones_that_their_types_list_and_every_id_resolves_back_to_itself()
	{
		foreach (LoadedSolution loaded in new[] { _loaded, _sample })
		{
			HashSet<SymbolIdentity> found = [];
			HashSet<SymbolIdentity> types = [];
			foreach (char letter in "abcdefghijklmnopqrstuvwxyz_")
			{
				found.UnionWith((await FindAsync(loaded, letter.ToString())).Members.Select(static member => member.Id));
				types.UnionWith((await SolutionQueries.FindTypesAsync(loaded, letter.ToString(), exactOnly: false, int.MaxValue, CancellationToken))
					.Types
					.Select(static type => type.Id));
			}

			HashSet<SymbolIdentity> listed = [];
			foreach (SymbolIdentity type in types)
			{
				listed.UnionWith((await SolutionQueries.GetTypeMembersAsync(loaded, type, CancellationToken))
					.Members
					.Where(static member => !member.DocumentationId!.StartsWith("T:", StringComparison.Ordinal))
					.Select(member => type with { DocumentationId = member.DocumentationId! }));
			}

			Assert.NotEmpty(found);
			Assert.Equal(listed, found);

			// The broken project declares one ID twice, which has a test of its own.
			foreach (SymbolIdentity id in found.Where(static id => id.Project != s_broken))
			{
				Assert.Equal(id, (await FindReferencesAsync(loaded, id)).Symbol);
			}
		}
	}

	[Fact]
	public async Task Members_that_are_declared_twice_are_both_returned_and_never_chosen_between()
	{
		MemberSearchResult result = await FindAsync(_loaded, "Twice");

		Assert.Equal(2, result.TotalMatches);
		Assert.Equal(["Repeated.cs:6", "Repeated.cs:8"], result.Members.Select(static member => Locate(member)));
		Assert.True(result.LoadProblemCount > 0);

		AnalysisException exception = await Assert.ThrowsAsync<AnalysisException>(() =>
			FindReferencesAsync(_loaded, result.Members[0].Id));
		Assert.Contains("declares 2 members with the ID 'M:Broken.Repeated.Twice'", exception.Message);
	}

	[Theory]
	[InlineData("e", null)]
	[InlineData("Describe", null)]
	[InlineData("Name", null)]
	[InlineData("Circle", MemberKind.Constructor)]
	public async Task The_first_members_in_order_are_returned_whatever_the_limit(string name, MemberKind? kind)
	{
		MemberSearchResult all = await FindAsync(_sample, name, kind);

		Assert.Equal(all.TotalMatches, all.Members.Count);
		foreach (int limit in Enumerable.Range(1, Math.Min(all.TotalMatches, 40)).Append(all.TotalMatches - 1).Append(all.TotalMatches + 1))
		{
			MemberSearchResult limited = await SolutionQueries.FindMembersAsync(_sample, name, kind, Math.Max(limit, 1), CancellationToken);

			Assert.Equal(all.TotalMatches, limited.TotalMatches);
			Assert.Equal(all.TotalExactMatches, limited.TotalExactMatches);
			Assert.Equivalent(all.Members.Take(Math.Max(limit, 1)), limited.Members, strict: true);
		}
	}

	[Fact]
	public async Task The_order_is_the_same_each_time_that_the_solution_is_loaded()
	{
		// Roslyn's own order of source-generated files is a different one each time.
		using LoadedSolution again = await LoadedSolution.LoadAsync(FixtureSolutions.Sample, CancellationToken);
		MemberSearchResult first = await FindAsync(_sample, "e");
		MemberSearchResult second = await FindAsync(again, "e");

		Assert.Contains(first.Members, static member => member.Locations[0].IsSourceGenerated);
		Assert.Equal(first.Members.Select(static member => member.Id), second.Members.Select(static member => member.Id));
		Assert.Equivalent(first, second, strict: true);
	}

	[Theory]
	[InlineData(" ", null, 50, "can't be blank")]
	[InlineData("Reset", null, 0, "at least one")]
	[InlineData("Reset", 99, 50, "'99' isn't a kind of member. The kinds are: Constructor, Event, Field, Method, Operator, Property.")]
	public async Task An_invalid_argument_is_an_error(string name, int? kind, int maxResults, string expectedMessage)
	{
		AnalysisException exception = await Assert.ThrowsAsync<AnalysisException>(() =>
			SolutionQueries.FindMembersAsync(_loaded, name, (MemberKind?)kind, maxResults, CancellationToken));

		Assert.Contains(expectedMessage, exception.Message);
	}

	private static Task<MemberSearchResult> FindAsync(LoadedSolution loaded, string name, MemberKind? kind = null)
	{
		return SolutionQueries.FindMembersAsync(loaded, name, kind, int.MaxValue, CancellationToken);
	}

	private static Task<ReferencesResult> FindReferencesAsync(LoadedSolution loaded, SymbolIdentity id)
	{
		return SolutionQueries.FindReferencesAsync(loaded, id, maxResults: 50, includeUnresolved: false, CancellationToken);
	}

	private static string Locate(MemberMatch member)
	{
		SourceLocation location = Assert.Single(member.Locations);

		return $"{Path.GetFileName(location.File)}:{location.Line}";
	}

	/// <summary>
	/// Represents the member solution, restored and loaded once for this class.
	/// </summary>
	public sealed class LoadedMembers : IAsyncLifetime
	{
		private LoadedSolution? _loaded;

		public LoadedSolution Loaded => _loaded ?? throw new InvalidOperationException("The fixture isn't initialized.");

		public async ValueTask InitializeAsync()
		{
			await FixtureSolutions.RestoreAsync(FixtureSolutions.Member, TestContext.Current.CancellationToken);
			_loaded = await LoadedSolution.LoadAsync(FixtureSolutions.Member, TestContext.Current.CancellationToken);
		}

		public ValueTask DisposeAsync()
		{
			_loaded?.Dispose();

			return ValueTask.CompletedTask;
		}
	}
}
