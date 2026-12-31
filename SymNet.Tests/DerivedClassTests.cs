using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Tests the search for the classes that derive from a class, in every kind of declaration that can hide or confuse them.
/// </summary>
[Collection<InheritanceCollection>]
public sealed class DerivedClassTests
{
	private static readonly ProjectIdentity s_contracts = new("Contracts/Contracts.csproj", "net10.0");
	private static readonly ProjectIdentity s_legacyContracts = new("LegacyContracts/LegacyContracts.csproj", "net10.0");
	private static readonly ProjectIdentity s_models = new("Models/Models.csproj", "net11.0");
	private static readonly ProjectIdentity s_pluginsNet10 = new("Plugins/Plugins.csproj", "net10.0");
	private static readonly ProjectIdentity s_pluginsNet11 = new("Plugins/Plugins.csproj", "net11.0");

	private readonly LoadedSolution _generator;
	private readonly LoadedSolution _generatorAgain;
	private readonly LoadedSolution _loaded;

	private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

	public DerivedClassTests(InheritanceCollection.LoadedSolutions solutions)
	{
		_generator = solutions.Generator;
		_generatorAgain = solutions.GeneratorAgain;
		_loaded = solutions.Inheritance;
	}

	[Fact]
	public async Task Derived_classes_at_every_depth_say_which_class_they_come_through()
	{
		Assert.Empty(_loaded.Problems);

		ImplementationsResult result = await FindAsync(_loaded, s_contracts, "T:Contracts.Entity");

		// Goblin names its base class through an alias from another file. The classes of the project with two target
		// frameworks are there once for each, and Familiar has another base class in each.
		Assert.Equal(
			[
				"Contracts.Chest (net10.0): direct",
				"Contracts.Combatant (net10.0): direct",
				"Contracts.Player (net10.0): through Contracts.Combatant (net10.0)",
				"Contracts.Warrior (net10.0): through Contracts.Player (net10.0)",
				"Models.Arena.Boss (net11.0): through Contracts.Combatant (net10.0)",
				"Models.Arena.Boss.SecondPhase (net11.0): through Models.Arena.Boss (net11.0)",
				"Models.Captain (net11.0) in Models/FileLocalA.cs: through Models.Minion (net11.0) in Models/FileLocalA.cs",
				"Models.Captain (net11.0) in Models/FileLocalB.cs: through Models.Minion (net11.0) in Models/FileLocalB.cs",
				"Models.Cleric (net11.0): through Plugins.Healer (net11.0)",
				"Models.Goblin (net11.0): through Contracts.Combatant (net10.0)",
				"Models.Hobgoblin (net11.0): through Models.Goblin (net11.0)",
				"Models.Minion (net11.0) in Models/FileLocalA.cs: through Contracts.Player (net10.0)",
				"Models.Minion (net11.0) in Models/FileLocalB.cs: through Contracts.Player (net10.0)",
				"Models.Ranger (net11.0): through Contracts.Player (net10.0)",
				"Models.Rogue (net11.0): through Contracts.Player (net10.0)",
				"Models.Warrior (net11.0): through Contracts.Combatant (net10.0)",
				"Plugins.Bard (net11.0): through Contracts.Combatant (net10.0)",
				"Plugins.Familiar (net10.0): direct",
				"Plugins.Familiar (net11.0): through Contracts.Combatant (net10.0)",
				"Plugins.Healer (net10.0): through Contracts.Player (net10.0)",
				"Plugins.Healer (net11.0): through Contracts.Player (net10.0)",
				"Plugins.Priest (net10.0): through Plugins.Healer (net10.0)",
				"Plugins.Priest (net11.0): through Plugins.Healer (net11.0)",
			],
			Describe(result));
		Assert.Equal(new SymbolIdentity(s_contracts, "T:Contracts.Entity"), result.Type.Id);
		Assert.Equal("Class", result.Type.Kind);
		Assert.Equal(0, result.LoadProblemCount);
	}

	[Fact]
	public async Task Derived_classes_stay_within_the_target_framework_of_the_base_class()
	{
		ImplementationsResult net10 = await FindAsync(_loaded, s_pluginsNet10, "T:Plugins.Healer");
		ImplementationsResult net11 = await FindAsync(_loaded, s_pluginsNet11, "T:Plugins.Healer");

		// The project of Cleric also depends on the older framework, through another project, but isn't compiled against it.
		Assert.Equal(["Plugins.Priest (net10.0): direct"], Describe(net10));
		Assert.Equal(["Models.Cleric (net11.0): direct", "Plugins.Priest (net11.0): direct"], Describe(net11));
	}

	[Fact]
	public async Task Derived_classes_of_a_generic_class_include_those_of_every_constructed_form()
	{
		Assert.Equal(
			[
				"Contracts.Derived<T> (net10.0): direct",
				"Contracts.FurtherDerived (net10.0): through Contracts.Derived<T> (net10.0)",
				"Contracts.Nested<T> (net10.0): direct",
				"Contracts.Specialized (net10.0): direct",
				"Models.Tally (net11.0): direct",
			],
			Describe(await FindAsync(_loaded, s_contracts, "T:Contracts.Base`1")));
		Assert.Equal(
			["Contracts.FurtherDerived (net10.0): direct"],
			Describe(await FindAsync(_loaded, s_contracts, "T:Contracts.Derived`1")));

		// This class only shares its name with the generic one.
		Assert.Equal(["Contracts.Plain (net10.0): direct"], Describe(await FindAsync(_loaded, s_contracts, "T:Contracts.Base")));

		// A class inside a generic class has no type parameters of its own, but still has a constructed form for each.
		Assert.Equal(
			["Contracts.Base<T>.SparePart (net10.0): direct", "Contracts.IntPart (net10.0): direct"],
			Describe(await FindAsync(_loaded, s_contracts, "T:Contracts.Base`1.Part")));
	}

	[Fact]
	public async Task Classes_with_the_same_id_in_different_projects_have_their_own_derived_classes()
	{
		// The project of Idol only sees this one through an extern alias.
		Assert.Equal(
			[
				"Contracts.Relic (net10.0): direct",
				"Models.Idol (net11.0): through Contracts.Relic (net10.0)",
			],
			Describe(await FindAsync(_loaded, s_legacyContracts, "T:Contracts.Entity")));

		// Two namespaces also have a class with this name.
		Assert.Empty((await FindAsync(_loaded, s_contracts, "T:Contracts.Warrior")).Implementations);
	}

	[Fact]
	public async Task Derived_classes_include_records_and_every_part_of_a_partial_class()
	{
		ImplementationsResult records = await FindAsync(_loaded, s_contracts, "T:Contracts.Item");
		ImplementationsResult players = await FindAsync(_loaded, s_contracts, "T:Contracts.Player");

		Assert.Equal(
			[
				"Contracts.Sword (net10.0): through Contracts.Weapon (net10.0)",
				"Contracts.Weapon (net10.0): direct",
				"Models.Bow (net11.0): through Contracts.Weapon (net10.0)",
			],
			Describe(records));
		Assert.All(records.Implementations, static record => Assert.Equal("Class", record.Type.Kind));

		// Only one of the two files names the base class.
		ImplementationSummary ranger = Assert.Single(
			players.Implementations,
			static implementation => implementation.Type.Name == "Models.Ranger");
		Assert.True(ranger.IsDirect);
		Assert.Equal(
			["Models/Characters.cs", "Models/Ranger.cs"],
			ranger.Type.Locations.Select(static location => location.File).Order(StringComparer.Ordinal));
	}

	[Fact]
	public async Task File_local_classes_have_only_the_derived_classes_from_their_own_file()
	{
		foreach (string file in new[] { "Models/FileLocalA.cs", "Models/FileLocalB.cs" })
		{
			ImplementationsResult result = await SolutionQueries.FindImplementationsAsync(
				_loaded,
				new SymbolIdentity(s_models, "T:Models.Minion", file),
				CancellationToken);

			Assert.Equal([$"Models.Captain (net11.0) in {file}: direct"], Describe(result));
		}
	}

	[Theory]
	[InlineData("T:Contracts.Warrior")]
	[InlineData("T:Contracts.Sword")]
	[InlineData("T:Contracts.Rules")]
	[InlineData("T:Contracts.Plain")]
	public async Task A_class_that_nothing_derives_from_has_no_derived_classes(string documentationId)
	{
		ImplementationsResult result = await FindAsync(_loaded, s_contracts, documentationId);

		Assert.Equal(documentationId, result.Type.Id.DocumentationId);
		Assert.Empty(result.Implementations);
	}

	[Theory]
	[InlineData("Models/Models.csproj", "net11.0", "T:Models.Payment", "Its kind is Struct.")]
	[InlineData("Contracts/Contracts.csproj", "net10.0", "T:Contracts.Rarity", "Its kind is Enum.")]
	[InlineData("Contracts/Contracts.csproj", "net10.0", "T:Contracts.Strike", "Its kind is Delegate.")]
	public async Task A_type_that_is_neither_an_interface_nor_a_class_is_an_error(
		string path,
		string targetFramework,
		string documentationId,
		string expectedMessage)
	{
		AnalysisException exception = await Assert.ThrowsAsync<AnalysisException>(() =>
			FindAsync(_loaded, new ProjectIdentity(path, targetFramework), documentationId));

		Assert.Contains("is neither an interface nor a class", exception.Message);
		Assert.EndsWith(expectedMessage, exception.Message);
	}

	[Fact]
	public async Task A_member_is_an_error()
	{
		AnalysisException exception = await Assert.ThrowsAsync<AnalysisException>(() =>
			FindAsync(_loaded, s_contracts, "P:Contracts.Weapon.Damage"));

		Assert.Contains("needs the ID of a type", exception.Message);
	}

	[Fact]
	public async Task Every_derived_class_can_be_passed_to_the_other_searches()
	{
		ImplementationsResult entities = await FindAsync(_loaded, s_contracts, "T:Contracts.Entity");
		foreach (ImplementationSummary implementation in entities.Implementations)
		{
			foreach (TypeSummary type in implementation.InheritedFrom.Prepend(implementation.Type))
			{
				TypeMembersResult members = await SolutionQueries.GetTypeMembersAsync(_loaded, type.Id, CancellationToken);
				Assert.Equivalent(type, members.Type, strict: true);
			}

			// The class that an indirect one comes through has to be the direct base class of that one.
			if (!implementation.IsDirect)
			{
				TypeSummary parent = Assert.Single(implementation.InheritedFrom);
				Assert.Contains(entities.Implementations, other => other.Type.Id == parent.Id);

				ImplementationsResult siblings = await SolutionQueries.FindImplementationsAsync(_loaded, parent.Id, CancellationToken);
				Assert.True(Assert.Single(siblings.Implementations, other => other.Type.Id == implementation.Type.Id).IsDirect);
			}
		}

		ReferencesResult references = await SolutionQueries.FindReferencesAsync(
			_loaded,
			Assert.Single(entities.Implementations, static each => each.Type.Name == "Models.Goblin").Type.Id,
			maxResults: 50,
			includeUnresolved: false,
			CancellationToken);
		Assert.Equal(1, references.TotalReferences);
	}

	[Fact]
	public async Task Derived_classes_from_source_generators_are_the_same_after_every_load()
	{
		Assert.Empty(_generator.Problems);

		ImplementationsResult first = await FindAsync(_generator, s_models, "T:Models.Order");
		ImplementationsResult second = await FindAsync(_generatorAgain, s_models, "T:Models.Order");

		// A generator writes all of Refund, the part of Quote with its base class, and six parts of Invoice.
		Assert.Equal(
			[
				"Models.Invoice (net11.0): direct",
				"Models.PartialRefund (net11.0): through Models.Refund (net11.0)",
				"Models.Quote (net11.0): direct",
				"Models.Refund (net11.0): direct",
			],
			Describe(first));
		Assert.Equal(
			[6, 0, 1, 1],
			first.Implementations.Select(static each => each.Type.Locations.Count(static location => location.IsSourceGenerated)));
		Assert.Equivalent(first, second, strict: true);
		Assert.Equal(Describe(first), Describe(second));
		Assert.Equal(
			first.Implementations.SelectMany(static each => each.Type.Locations),
			second.Implementations.SelectMany(static each => each.Type.Locations));
	}

	private static string[] Describe(ImplementationsResult result)
	{
		return [.. result.Implementations.Select(static implementation => $"{Describe(implementation.Type)}: "
			+ (implementation.IsDirect
				? string.Join(", ", implementation.InheritedFrom.Select(Describe).Prepend("direct"))
				: $"through {string.Join(", ", implementation.InheritedFrom.Select(Describe))}"))];
	}

	private static string Describe(TypeSummary type)
	{
		return $"{type.Name} ({type.Id.Project.TargetFramework}){(type.Id.SourceFile is string file ? $" in {file}" : "")}";
	}

	private static Task<ImplementationsResult> FindAsync(LoadedSolution loaded, ProjectIdentity project, string documentationId)
	{
		return SolutionQueries.FindImplementationsAsync(loaded, new SymbolIdentity(project, documentationId), CancellationToken);
	}
}
