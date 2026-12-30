using System.Text.Json;
using Microsoft.CodeAnalysis;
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
	[InlineData("P:Library.Bell.Volume", "Alarms.cs:17")]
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
