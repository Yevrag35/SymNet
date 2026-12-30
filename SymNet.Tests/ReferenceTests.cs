using SymNet.Analysis;

namespace SymNet.Tests;

public sealed class ReferenceTests : IClassFixture<ReferenceTests.LoadedReferences>
{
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
		ReferencesResult result = await this.FindAsync("T:Library.Bell", "M:Library.Bell.Ring");

		Assert.Equal("Library.Bell.Ring()", result.Symbol.Name);
		Assert.Equal(
			[
				"Uses.cs:12 in App.Uses.Name",
				"Uses.cs:17 in App.Uses.RingAll(Library.IAlarm, Library.Bell, Library.Siren, Library.Phone)",
				"Uses.cs:20 in App.Uses.RingAll(Library.IAlarm, Library.Bell, Library.Siren, Library.Phone)",
				"Uses.cs:21 in App.Uses.RingAll(Library.IAlarm, Library.Bell, Library.Siren, Library.Phone)",
				"Gaps.cs:12 (candidate) in Broken.Gaps.Check(Library.Bell)",
				"Alarms.cs:37 in Library.Siren.Ring()",
				"Alarms.cs:63 in Library.BellExtensions.extension(Library.Bell).RingTwice()",
				"Alarms.cs:64 in Library.BellExtensions.extension(Library.Bell).RingTwice()",
			],
			result.References.Select(static reference => Describe(reference)));
		Assert.Equal(8, result.TotalReferences);
		Assert.Equal("public string Name => nameof(Bell.Ring);", result.References[0].Text);
		Assert.Equal(36, result.References[0].Column);
	}

	[Fact]
	public async Task References_to_a_type_include_its_constructors_and_aliases()
	{
		ReferencesResult result = await this.FindAsync("T:Library.Bell");

		Assert.Equal(
			[
				"Uses.cs:2 in nothing",
				"Uses.cs:6 in App.Uses",
				"Uses.cs:10 in App.Uses._bell",
				"Uses.cs:10 (implicit) in App.Uses._bell",
				"Uses.cs:12 in App.Uses.Name",
				"Uses.cs:14 in App.Uses.RingAll(Library.IAlarm, Library.Bell, Library.Siren, Library.Phone)",
				"Uses.cs:21 in App.Uses.RingAll(Library.IAlarm, Library.Bell, Library.Siren, Library.Phone)",
				"Uses.cs:24 in App.Uses.Extend(Library.Bell)",
				"Uses.cs:30 in App.Uses.Hide(Library.Bell, object)",
				"Uses.cs:32 in App.Uses.Hide(Library.Bell, object)",
				"Uses.cs:32 in App.Uses.Hide(Library.Bell, object)",
				"Gaps.cs:8 in Broken.Gaps.Check(Library.Bell)",
				"Alarms.cs:15 in Library.Bell.Bell(int)",
				"Alarms.cs:32 in Library.Bell.operator +(Library.Bell, Library.Bell)",
				"Alarms.cs:32 in Library.Bell.operator +(Library.Bell, Library.Bell)",
				"Alarms.cs:32 in Library.Bell.operator +(Library.Bell, Library.Bell)",
				"Alarms.cs:35 in Library.Siren",
				"Alarms.cs:59 in Library.BellExtensions",
			],
			result.References.Select(static reference => Describe(reference)));
		Assert.Empty(result.RelatedMembers);
	}

	[Theory]
	[InlineData("T:Library.Bell", "M:Library.Bell.#ctor", "Uses.cs:10 (implicit)", "Alarms.cs:15")]
	[InlineData("T:Library.Bell", "M:Library.Bell.#ctor(System.Int32)", "Uses.cs:32")]
	[InlineData("T:Library.Bell", "M:Library.Bell.Dispose", "Uses.cs:32 (implicit)")]
	[InlineData("T:Library.Bell", "M:Library.Bell.op_Addition(Library.Bell,Library.Bell)", "Uses.cs:34")]
	[InlineData("T:Library.Bell", "M:Library.Bell.ToString", "Uses.cs:38")]
	[InlineData("T:Library.Bell", "P:Library.Bell.Volume", "Alarms.cs:17")]
	[InlineData("T:Library.IAlarm", "M:Library.IAlarm.Ring", "Uses.cs:16")]
	[InlineData("T:Library.Siren", "M:Library.Siren.Ring", "Uses.cs:18")]
	[InlineData("T:Library.Siren", "M:Library.Siren.ToString")]
	[InlineData("T:Library.Gong", "M:Library.Gong.Library#IAlarm#Ring")]
	[InlineData("T:Library.LoudAttribute", null, "Uses.cs:7")]
	public async Task References_are_found_however_the_source_makes_them(
		string typeId,
		string? memberId,
		params string[] expected)
	{
		ReferencesResult result = await this.FindAsync(typeId, memberId);

		Assert.Equal(expected, result.References.Select(static reference => Describe(reference).Split(" in ")[0]));
	}

	[Fact]
	public async Task References_to_an_extension_member_include_calls_to_its_static_form()
	{
		TypeIdentity extensions = new(s_library, "T:Library.BellExtensions");
		TypeMembersResult members = await SolutionQueries.GetTypeMembersAsync(
			_loaded,
			extensions,
			TestContext.Current.CancellationToken);

		ReferencesResult result = await this.FindAsync(
			extensions.DocumentationId,
			Assert.Single(members.Members).DocumentationId);

		Assert.Equal(
			["Uses.cs:26 in App.Uses.Extend(Library.Bell)", "Uses.cs:27 in App.Uses.Extend(Library.Bell)"],
			result.References.Select(static reference => Describe(reference)));
	}

	[Theory]
	[InlineData(
		"T:Library.Bell",
		"M:Library.Bell.Ring",
		"Implements Library.IAlarm.Ring()",
		"OverriddenBy Library.Siren.Ring()")]
	[InlineData(
		"T:Library.IAlarm",
		"M:Library.IAlarm.Ring",
		"ImplementedBy Library.Bell.Ring()",
		"ImplementedBy Library.Gong.Library.IAlarm.Ring()",
		"OverriddenBy Library.Siren.Ring()")]
	[InlineData(
		"T:Library.Siren",
		"M:Library.Siren.Ring",
		"Overrides Library.Bell.Ring()",
		"Implements Library.IAlarm.Ring()")]
	[InlineData("T:Library.Gong", "M:Library.Gong.Library#IAlarm#Ring", "Implements Library.IAlarm.Ring()")]
	[InlineData(
		"T:Library.Siren",
		"M:Library.Siren.ToString",
		"Overrides Library.Bell.ToString()",
		"Overrides object.ToString() (outside the solution)")]
	[InlineData(
		"T:Library.Tape",
		"M:Library.Tape.DisposeAsync",
		"Overrides System.IO.Stream.DisposeAsync() (outside the solution)",
		"Implements System.IAsyncDisposable.DisposeAsync() (outside the solution)")]
	[InlineData("T:Library.Phone", "M:Library.Phone.Ring")]
	public async Task Related_members_are_listed_with_ids_that_can_be_asked_about(
		string typeId,
		string memberId,
		params string[] expected)
	{
		ReferencesResult result = await this.FindAsync(typeId, memberId);

		Assert.Equal(
			expected,
			result.RelatedMembers.Select(static related =>
				$"{related.Relation} {related.Member.Name}{(related.Member.TypeId is null ? " (outside the solution)" : "")}"));
		foreach (SymbolSummary member in result.RelatedMembers
			.Select(static related => related.Member)
			.Concat(result.References.Select(static reference => reference.Container).OfType<SymbolSummary>())
			.Where(static member => member.TypeId is not null))
		{
			ReferencesResult next = await SolutionQueries.FindReferencesAsync(
				_loaded,
				member.TypeId!,
				member.MemberId,
				maxResults: 1,
				includeUnresolved: false,
				TestContext.Current.CancellationToken);

			Assert.Equal(member, next.Symbol);
		}
	}

	[Fact]
	public async Task No_load_problems_does_not_mean_that_the_solution_compiles()
	{
		Microsoft.CodeAnalysis.Project broken = _loaded.Solution.Projects.Single(static project => project.Name == "Broken");
		Microsoft.CodeAnalysis.Compilation? compilation =
			await broken.GetCompilationAsync(TestContext.Current.CancellationToken);

		Assert.Empty(_loaded.Problems);
		Assert.Contains(
			compilation!.GetDiagnostics(TestContext.Current.CancellationToken),
			static diagnostic => diagnostic.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
	}

	[Fact]
	public async Task Unresolved_uses_are_only_looked_for_on_request()
	{
		ReferencesResult without = await this.FindAsync("T:Library.Bell", "M:Library.Bell.Ring");
		ReferencesResult with = await this.FindAsync("T:Library.Bell", "M:Library.Bell.Ring", includeUnresolved: true);

		Assert.Null(without.Unresolved);
		Assert.Null(without.TotalUnresolved);
		Assert.Equivalent(without.References, with.References, strict: true);

		// Loading doesn't report a problem, because the only errors are in method bodies.
		Assert.Equal(0, with.LoadProblemCount);
		Assert.Equal(
			["Gaps.cs:11 NotFound: found.Ring();", "Gaps.cs:15 Dynamic: late.Ring();"],
			with.Unresolved!.Select(static place =>
				$"{Path.GetFileName(place.Location.File)}:{place.Location.Line} {place.Reason}: {place.Text}"));
		Assert.Equal(2, with.TotalUnresolved);
	}

	[Fact]
	public async Task Unresolved_uses_are_unknown_for_a_member_that_code_uses_without_a_name()
	{
		ReferencesResult result = await this.FindAsync(
			"T:Library.Bell",
			"M:Library.Bell.op_Addition(Library.Bell,Library.Bell)",
			includeUnresolved: true);

		Assert.Null(result.Unresolved);
	}

	[Fact]
	public async Task The_limit_applies_to_each_list_but_not_to_the_totals()
	{
		ReferencesResult result = await SolutionQueries.FindReferencesAsync(
			_loaded,
			new TypeIdentity(s_library, "T:Library.Bell"),
			"M:Library.Bell.Ring",
			maxResults: 1,
			includeUnresolved: true,
			TestContext.Current.CancellationToken);

		Assert.Single(result.References);
		Assert.Equal(8, result.TotalReferences);
		Assert.Single(result.Unresolved!);
		Assert.Equal(2, result.TotalUnresolved);
	}

	[Fact]
	public async Task References_stay_within_the_target_framework_of_the_symbol()
	{
		ProjectIdentity net10 = new("Shapes/Shapes.csproj", "net10.0");
		ProjectIdentity net11 = new("Shapes/Shapes.csproj", "net11.0");

		ReferencesResult area10 = await FindAsync(_sample, new TypeIdentity(net10, "T:Shapes.IShape"), "P:Shapes.IShape.Area");
		ReferencesResult area11 = await FindAsync(_sample, new TypeIdentity(net11, "T:Shapes.IShape"), "P:Shapes.IShape.Area");
		ReferencesResult shape10 = await FindAsync(_sample, new TypeIdentity(net10, "T:Shapes.IShape"), memberId: null);

		// Only the net11.0 build of the project is referenced by another project, which is the only one to use the property.
		Assert.Empty(area10.References);
		Assert.Equal(3, area11.TotalReferences);
		Assert.All(area11.References, static reference => Assert.Equal("Rendering/Rendering.csproj", reference.Project.Path));
		Assert.Equal(net10, Assert.Single(shape10.References).Project);
		Assert.All(area10.RelatedMembers, related => Assert.Equal(net10, related.Member.TypeId!.Project));
	}

	[Fact]
	public async Task References_in_source_generated_files_are_marked()
	{
		TypeSearchResult types = await SolutionQueries.FindTypesAsync(
			_sample,
			"UpperCase",
			maxResults: 1,
			TestContext.Current.CancellationToken);

		ReferencesResult result = await FindAsync(_sample, Assert.Single(types.Types).Id, memberId: null);

		Assert.NotEmpty(result.References);
		Assert.All(result.References, static reference => Assert.True(reference.Location.IsSourceGenerated));
		Assert.All(result.References, static reference => Assert.NotEmpty(reference.Text));
	}

	[Theory]
	[InlineData("M:Library.Bell.Missing")]
	[InlineData("M:Library.IAlarm.Ring")]
	public async Task A_member_that_the_type_does_not_declare_is_an_error(string memberId)
	{
		AnalysisException exception = await Assert.ThrowsAsync<AnalysisException>(() =>
			this.FindAsync("T:Library.Bell", memberId));

		Assert.Contains($"doesn't declare a member with the ID '{memberId}'", exception.Message);
	}

	private static string Describe(ReferenceSummary reference)
	{
		string flags = (reference.IsImplicit ? " (implicit)" : "") + (reference.IsCandidate ? " (candidate)" : "");

		return $"{Path.GetFileName(reference.Location.File)}:{reference.Location.Line}{flags} in {reference.Container?.Name ?? "nothing"}";
	}

	private static Task<ReferencesResult> FindAsync(
		LoadedSolution loaded,
		TypeIdentity typeId,
		string? memberId,
		bool includeUnresolved = false)
	{
		return SolutionQueries.FindReferencesAsync(
			loaded,
			typeId,
			memberId,
			maxResults: 50,
			includeUnresolved,
			TestContext.Current.CancellationToken);
	}

	private Task<ReferencesResult> FindAsync(string typeId, string? memberId = null, bool includeUnresolved = false)
	{
		return FindAsync(_loaded, new TypeIdentity(s_library, typeId), memberId, includeUnresolved);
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
