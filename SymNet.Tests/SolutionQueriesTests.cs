using SymNet.Analysis;

namespace SymNet.Tests;

public sealed class SolutionQueriesTests
{
	private static readonly ProjectIdentity s_legacy = new("Legacy/Shapes.csproj", "net10.0");
	private static readonly ProjectIdentity s_rendering = new("Rendering/Rendering.csproj", "net11.0");
	private static readonly ProjectIdentity s_shapesNet10 = new("Shapes/Shapes.csproj", "net10.0");
	private static readonly ProjectIdentity s_shapesNet11 = new("Shapes/Shapes.csproj", "net11.0");

	private readonly LoadedSolution _loaded;

	public SolutionQueriesTests(SampleSolutionFixture sample)
	{
		_loaded = sample.Loaded;
	}

	[Fact]
	public async Task Find_types_keeps_projects_and_target_frameworks_apart()
	{
		TypeSearchResult result = await this.FindTypesAsync("Circle");

		Assert.Equal(
			[
				("Shapes.Circle", s_legacy),
				("Shapes.Circle", s_shapesNet10),
				("Shapes.Circle", s_shapesNet11),
				("Rendering.CircleRenderer", s_rendering),
				("Rendering.LabeledCircle", s_rendering),
			],
			result.Types.Select(static type => (type.Name, type.Id.Project)));
		Assert.Equal(5, result.TotalMatches);
		Assert.Equal(3, result.TotalExactMatches);
	}

	[Fact]
	public async Task Find_types_can_leave_out_the_types_whose_name_only_contains_the_text()
	{
		TypeSearchResult result = await this.FindTypesAsync("circle", exactOnly: true);

		Assert.Equal(
			[("Shapes.Circle", s_legacy), ("Shapes.Circle", s_shapesNet10), ("Shapes.Circle", s_shapesNet11)],
			result.Types.Select(static type => (type.Name, type.Id.Project)));
		Assert.Equal(3, result.TotalMatches);
		Assert.Equal(3, result.TotalExactMatches);
	}

	[Theory]
	[InlineData("Circl", 5)]
	[InlineData("Shapes.Circle", 0)]
	[InlineData("Layer<TShape>", 0)]
	public async Task Find_types_says_when_no_match_is_exact(string name, int expectedMatches)
	{
		TypeSearchResult all = await this.FindTypesAsync(name);
		TypeSearchResult exact = await this.FindTypesAsync(name, exactOnly: true);

		Assert.Equal(expectedMatches, all.TotalMatches);
		Assert.Equal(0, all.TotalExactMatches);

		// A longer name is never returned in place of the one that was asked for.
		Assert.Empty(exact.Types);
		Assert.Equal(0, exact.TotalMatches);
		Assert.Equal(0, exact.TotalExactMatches);
	}

	[Fact]
	public async Task Find_types_returns_the_same_exact_matches_with_and_without_the_others()
	{
		HashSet<string> names = [];
		foreach (char letter in "abcdefghijklmnopqrstuvwxyz")
		{
			TypeSearchResult found = await this.FindTypesAsync(letter.ToString(), maxResults: int.MaxValue);
			names.UnionWith(found.Types.Select(static type => GetSimpleName(type)));
		}

		// These are a nested generic type, two file-local types, an interface, and a type in a source-generated file.
		Assert.Superset(new HashSet<string> { "Layer", "Helper", "IRenderer", "RunnerFactory" }, names);
		foreach (string name in names)
		{
			TypeSearchResult all = await this.FindTypesAsync(name, maxResults: int.MaxValue);
			TypeSearchResult exact = await this.FindTypesAsync(name, exactOnly: true, int.MaxValue);

			Assert.NotEmpty(exact.Types);
			Assert.All(exact.Types, type => Assert.Equal(name, GetSimpleName(type)));
			Assert.DoesNotContain(all.Types.Skip(exact.Types.Count), type => GetSimpleName(type) == name);
			Assert.Equivalent(all.Types.Take(all.TotalExactMatches), exact.Types, strict: true);
			Assert.Equal(all.TotalExactMatches, exact.TotalExactMatches);
			Assert.Equal(exact.Types.Count, exact.TotalMatches);
		}
	}

	[Fact]
	public async Task Find_types_omits_a_type_from_a_target_framework_that_does_not_compile_it()
	{
		TypeSearchResult result = await this.FindTypesAsync("hexagon");

		Assert.Equal(s_shapesNet11, Assert.Single(result.Types).Id.Project);
	}

	[Fact]
	public async Task Find_types_includes_nested_generic_types_and_every_part_of_a_partial_type()
	{
		TypeSummary layer = Assert.Single((await this.FindTypesAsync("Layer")).Types);
		TypeSummary canvas = Assert.Single((await this.FindTypesAsync("Canvas")).Types);

		Assert.Equal("Rendering.Canvas.Layer<TShape>", layer.Name);
		Assert.Equal("T:Rendering.Canvas.Layer`1", layer.Id.DocumentationId);
		Assert.Equal(
			["Rendering/Canvas-Drawing.cs", "Rendering/Canvas.cs"],
			canvas.Locations.Select(static location => location.File).Order(StringComparer.Ordinal));
	}

	[Fact]
	public async Task Locations_in_source_generated_files_are_marked()
	{
		TypeSummary parser = Assert.Single((await this.FindTypesAsync("LabelParser")).Types);
		TypeSummary generated = Assert.Single((await this.FindTypesAsync("UpperCase")).Types);

		SourceLocation written = Assert.Single(parser.Locations, static location => !location.IsSourceGenerated);
		Assert.Equal("Rendering/LabelParser.cs", written.File);

		SourceLocation otherPart = Assert.Single(parser.Locations, static location => location.IsSourceGenerated);
		Assert.EndsWith("/RegexGenerator.g.cs", otherPart.File);
		Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(FixtureSolutions.Sample)!, otherPart.File)));

		Assert.True(Assert.Single(generated.Locations).IsSourceGenerated);
		Assert.All(
			(await this.GetMembersAsync(generated.Id)).Members.SelectMany(static member => member.Locations),
			static location => Assert.True(location.IsSourceGenerated));
	}

	[Fact]
	public async Task Everything_in_generated_files_comes_last_in_the_order_of_their_paths()
	{
		// Roslyn's own order of these files is a different one each time that the solution is loaded.
		TypeMembersResult context = await this.GetMembersAsync(new SymbolIdentity(s_rendering, "T:Rendering.LabelContext"));

		Assert.Equal("Rendering/LabelContext.cs", context.Type.Locations[0].File);
		SourceLocation[] generated = [.. context.Type.Locations.Skip(1)];
		Assert.All(generated, static location => Assert.True(location.IsSourceGenerated));
		Assert.Contains(generated, static location => location.File.EndsWith("/RegexGenerator.g.cs"));
		Assert.Contains(generated, static location => location.File.EndsWith("/LabelContext.Size.g.cs"));
		Assert.Contains(generated, static location => location.File.EndsWith("/LabelContext.PropertyNames.g.cs"));
		Assert.Equal(generated.OrderBy(static location => location.File, StringComparer.Ordinal), generated);

		// A generator implements this one, but its declaration is in a file that isn't generated.
		Assert.Equal("M:Rendering.LabelContext.LowerCase", context.Members[0].DocumentationId);
		SourceLocation[] members = [.. context.Members.Skip(1).Select(static member => member.Locations[0])];
		Assert.All(members, static location => Assert.True(location.IsSourceGenerated));
		Assert.Equal(
			members
				.OrderBy(static location => location.File, StringComparer.Ordinal)
				.ThenBy(static location => location.Line),
			members);
	}

	[Fact]
	public async Task Locations_of_a_partial_member_are_its_declaration_and_then_its_implementation()
	{
		TypeMembersResult gauge = await this.GetMembersAsync(new SymbolIdentity(s_rendering, "T:Rendering.Gauge"));
		TypeMembersResult parser = await this.GetMembersAsync(new SymbolIdentity(s_rendering, "T:Rendering.LabelParser"));

		Assert.Equal(
			[
				"Constructor .ctor: Gauge.cs:6, Gauge-Implementation.cs:7",
				"Event Emptied: Gauge.cs:8, Gauge-Implementation.cs:12",
				"Field _limit: Gauge-Implementation.cs:5",
				"Method IsFull: Gauge.cs:12, Gauge-Implementation.cs:28",
				"Method OnLevelChanged: Gauge.cs:15",
				"Property Level: Gauge.cs:10, Gauge-Implementation.cs:18",
			],
			gauge.Members.Select(static member => Describe(member)).Order(StringComparer.Ordinal));
		Assert.Equal(
			[false, true],
			Assert.Single(parser.Members).Locations.Select(static location => location.IsSourceGenerated));

		static string Describe(MemberSummary member)
		{
			// Reads the name from an ID such as M:Rendering.Gauge.#ctor(System.Double).
			string name = member.DocumentationId!.Split('(')[0].Split('.')[^1].Replace('#', '.');

			return $"{member.Kind} {name}: "
				+ string.Join(", ", member.Locations.Select(static location => $"{Path.GetFileName(location.File)}:{location.Line}"));
		}
	}

	[Fact]
	public async Task Find_types_reports_how_many_matches_the_limit_left_out()
	{
		TypeSearchResult result = await SolutionQueries.FindTypesAsync(
			_loaded,
			"Circle",
			exactOnly: false,
			maxResults: 2,
			TestContext.Current.CancellationToken);

		Assert.Equal(5, result.TotalMatches);
		Assert.Equal(3, result.TotalExactMatches);
		Assert.Equal(2, result.Types.Count);
	}

	[Theory]
	[InlineData("e", false)]
	[InlineData("circle", false)]
	[InlineData("circle", true)]
	[InlineData("Helper", false)]
	[InlineData("Helper", true)]
	public async Task Find_types_returns_the_first_types_in_order_whatever_the_limit(string name, bool exactOnly)
	{
		TypeSearchResult all = await this.FindTypesAsync(name, exactOnly, int.MaxValue);

		Assert.Equal(all.TotalMatches, all.Types.Count);
		Assert.Equal(
			all.Types
				.OrderByDescending(type => type.Name.Split('.')[^1].Equals(name, StringComparison.OrdinalIgnoreCase))
				.ThenBy(static type => type.Name, StringComparer.Ordinal)
				.ThenBy(static type => type.Id.Project.ToString(), StringComparer.Ordinal)
				.ThenBy(static type => type.Id.SourceFile, StringComparer.Ordinal)
				.Select(static type => type.Id),
			all.Types.Select(static type => type.Id));
		for (int limit = 1; limit <= all.TotalMatches; limit++)
		{
			TypeSearchResult limited = await SolutionQueries.FindTypesAsync(
				_loaded,
				name,
				exactOnly,
				limit,
				TestContext.Current.CancellationToken);

			Assert.Equal(all.TotalMatches, limited.TotalMatches);
			Assert.Equal(all.TotalExactMatches, limited.TotalExactMatches);
			Assert.Equivalent(all.Types.Take(limit), limited.Types, strict: true);
		}
	}

	[Fact]
	public async Task Every_type_found_resolves_back_to_itself()
	{
		foreach (string name in new[] { "Circle", "Shape", "Square", "Canvas", "Layer", "Helper", "Size", "Render", "UpperCase" })
		{
			foreach (TypeSummary type in (await this.FindTypesAsync(name)).Types)
			{
				TypeMembersResult members = await this.GetMembersAsync(type.Id);

				Assert.Equivalent(type, members.Type, strict: true);
			}
		}
	}

	[Fact]
	public async Task File_local_types_with_the_same_id_are_told_apart_by_their_source_file()
	{
		TypeSearchResult result = await this.FindTypesAsync("Helper");

		Assert.Equal(2, result.Types.Count);
		Assert.Single(result.Types.Select(static type => type.Id.DocumentationId).Distinct());

		TypeSummary second = Assert.Single(result.Types, static type => type.Id.SourceFile == "Rendering/FileLocalB.cs");
		TypeMembersResult members = await this.GetMembersAsync(second.Id);
		Assert.Equal("public int FromB { get; set; }", members.Members[0].Signature);

		AnalysisException exception = await Assert.ThrowsAsync<AnalysisException>(() =>
			this.GetMembersAsync(second.Id with { SourceFile = null }));
		Assert.Contains("Rendering/FileLocalA.cs, Rendering/FileLocalB.cs", exception.Message);
	}

	[Fact]
	public async Task Members_differ_between_the_target_frameworks_of_one_type()
	{
		TypeMembersResult net10 = await this.GetMembersAsync(new SymbolIdentity(s_shapesNet10, "T:Shapes.IShape"));
		TypeMembersResult net11 = await this.GetMembersAsync(new SymbolIdentity(s_shapesNet11, "T:Shapes.IShape"));

		Assert.Equal(["double Area { get; }"], net10.Members.Select(static member => WithoutModifiers(member)));
		Assert.Equal(
			["double Area { get; }", "string Describe()"],
			net11.Members.Select(static member => WithoutModifiers(member)));

		// Interface members are always public and abstract, so the modifiers aren't what this test is about.
		static string WithoutModifiers(MemberSummary member)
		{
			return member.Signature.Replace("public ", "").Replace("abstract ", "");
		}
	}

	[Fact]
	public async Task Members_are_the_ones_written_in_source()
	{
		TypeMembersResult circle = await this.GetMembersAsync(new SymbolIdentity(s_shapesNet11, "T:Shapes.Circle"));

		Assert.Equal(
			[
				("Field", "private readonly double _radius"),
				("Constructor", "public Circle(double radius)"),
				("Event", "public event System.EventHandler? Resized"),
				("Property", "public double Area { get; }"),
				("Method", "public string Describe()"),
				("Method", "public string Describe(string prefix)"),
				("Method", "public void Resize()"),
			],
			circle.Members.Select(static member => (member.Kind, member.Signature)));
	}

	[Fact]
	public async Task Members_of_a_record_include_its_positional_properties_but_nothing_synthesized()
	{
		TypeMembersResult size = await this.GetMembersAsync(new SymbolIdentity(s_rendering, "T:Rendering.Size"));

		Assert.Equal(
			[
				"Constructor: public Size(double Width, double Height)",
				"Field: public const double Unit = 1",
				"Property: public double Height { get; init; }",
				"Property: public double Width { get; init; }",
				"UserDefinedOperator: public static Rendering.Size operator +(Rendering.Size left, Rendering.Size right)",
			],
			size.Members.Select(static member => $"{member.Kind}: {member.Signature}").Order(StringComparer.Ordinal));
	}

	[Fact]
	public async Task Members_of_an_extension_block_name_their_own_block()
	{
		TypeMembersResult extensions = await this.GetMembersAsync(
			new SymbolIdentity(s_rendering, "T:Rendering.ShapeExtensions"));

		Assert.Equal(
			[
				("public bool HasArea { get; }", "Rendering.ShapeExtensions.extension(Rendering.Canvas)"),
				("public bool IsEmpty { get; }", "Rendering.ShapeExtensions.extension(Shapes.IShape)"),
				("public double Scale(double factor)", "Rendering.ShapeExtensions.extension(Shapes.IShape)"),
				("public static double Half(double area)", null),
			],
			extensions.Members
				.Select(static member => (member.Signature, member.ExtensionBlock))
				.OrderBy(static member => member.Signature, StringComparer.Ordinal));
	}

	[Fact]
	public async Task Implementations_stay_within_the_target_framework_of_the_interface()
	{
		ImplementationsResult net10 = await this.FindImplementationsAsync(new SymbolIdentity(s_shapesNet10, "T:Shapes.IShape"));
		ImplementationsResult net11 = await this.FindImplementationsAsync(new SymbolIdentity(s_shapesNet11, "T:Shapes.IShape"));
		ImplementationsResult legacy = await this.FindImplementationsAsync(new SymbolIdentity(s_legacy, "T:Shapes.IShape"));

		Assert.Equal(
			[("Shapes.Circle", s_shapesNet10)],
			net10.Implementations.Select(static implementation => (implementation.Type.Name, implementation.Type.Id.Project)));
		Assert.Equal(
			[
				("Shapes.Circle", s_shapesNet11),
				("Shapes.Hexagon", s_shapesNet11),
				("Shapes.Square", s_shapesNet11),
				("Rendering.LabeledCircle", s_rendering),
			],
			net11.Implementations.Select(static implementation => (implementation.Type.Name, implementation.Type.Id.Project)));
		Assert.Equal(
			[("Shapes.Circle", s_legacy)],
			legacy.Implementations.Select(static implementation => (implementation.Type.Name, implementation.Type.Id.Project)));
	}

	[Fact]
	public async Task Implementations_of_a_generic_interface_include_types_that_close_it()
	{
		ImplementationsResult result = await this.FindImplementationsAsync(
			new SymbolIdentity(s_rendering, "T:Rendering.IRenderer`1"));

		ImplementationSummary implementation = Assert.Single(result.Implementations);
		Assert.Equal("Rendering.CircleRenderer", implementation.Type.Name);
		Assert.True(implementation.IsDirect);
	}

	[Fact]
	public async Task Implementations_reject_a_type_that_is_neither_an_interface_nor_a_class()
	{
		AnalysisException exception = await Assert.ThrowsAsync<AnalysisException>(() =>
			this.FindImplementationsAsync(new SymbolIdentity(s_rendering, "T:Rendering.Size")));

		Assert.Contains("'Rendering.Size' is neither an interface nor a class", exception.Message);
	}

	[Fact]
	public async Task Derived_classes_stay_within_the_target_framework_of_the_class()
	{
		ImplementationsResult net10 = await this.FindImplementationsAsync(new SymbolIdentity(s_shapesNet10, "T:Shapes.Circle"));
		ImplementationsResult net11 = await this.FindImplementationsAsync(new SymbolIdentity(s_shapesNet11, "T:Shapes.Circle"));
		ImplementationsResult legacy = await this.FindImplementationsAsync(new SymbolIdentity(s_legacy, "T:Shapes.Circle"));

		Assert.Empty(net10.Implementations);
		Assert.Equal("Rendering.LabeledCircle", Assert.Single(net11.Implementations).Type.Name);
		Assert.Empty(legacy.Implementations);
	}

	[Theory]
	[InlineData("Nowhere/Nowhere.csproj", "net11.0", "T:Shapes.Circle", "has no project 'Nowhere/Nowhere.csproj'")]
	[InlineData("Shapes/Shapes.csproj", null, "T:Shapes.Circle", "are: net10.0, net11.0")]
	[InlineData("Shapes/Shapes.csproj", "net10.0", "T:Shapes.Hexagon", "doesn't declare a type")]
	[InlineData("Rendering/Rendering.csproj", "net11.0", "T:Shapes.Circle", "doesn't declare a type")]
	[InlineData("Rendering/Rendering.csproj", "net11.0", "T:System.String", "doesn't declare a type")]
	[InlineData("Rendering/Rendering.csproj", "net11.0", "not an ID", "doesn't declare a type")]
	public async Task An_identity_that_does_not_match_one_type_is_an_error(
		string path,
		string? targetFramework,
		string documentationId,
		string expectedMessage)
	{
		SymbolIdentity id = new(new ProjectIdentity(path, targetFramework), documentationId);

		AnalysisException exception = await Assert.ThrowsAsync<AnalysisException>(() => this.GetMembersAsync(id));

		Assert.Contains(expectedMessage, exception.Message);
	}

	private Task<ImplementationsResult> FindImplementationsAsync(SymbolIdentity id)
	{
		return SolutionQueries.FindImplementationsAsync(
			_loaded,
			id,
			directOnly: false,
			maxResults: int.MaxValue,
			TestContext.Current.CancellationToken);
	}

	private Task<TypeSearchResult> FindTypesAsync(string name, bool exactOnly = false, int maxResults = 50)
	{
		return SolutionQueries.FindTypesAsync(_loaded, name, exactOnly, maxResults, TestContext.Current.CancellationToken);
	}

	private Task<TypeMembersResult> GetMembersAsync(SymbolIdentity id)
	{
		return SolutionQueries.GetTypeMembersAsync(_loaded, id, TestContext.Current.CancellationToken);
	}

	private static string GetSimpleName(TypeSummary type)
	{
		// The text after the last dot of an ID such as T:Rendering.Canvas.Layer`1, without the number of type parameters.
		return type.Id.DocumentationId.Split('.')[^1].Split('`')[0];
	}
}
