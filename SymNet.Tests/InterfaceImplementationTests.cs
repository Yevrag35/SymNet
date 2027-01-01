using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Tests which types the search for the implementations of an interface finds, in every kind of declaration that can hide
/// or confuse them.
/// </summary>
[Collection<InheritanceCollection>]
public sealed class InterfaceImplementationTests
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

	public InterfaceImplementationTests(InheritanceCollection.LoadedSolutions solutions)
	{
		_generator = solutions.Generator;
		_generatorAgain = solutions.GeneratorAgain;
		_loaded = solutions.Inheritance;
	}

	[Fact]
	public async Task Implementations_are_found_when_a_global_alias_names_the_interface()
	{
		Assert.Empty(_loaded.Problems);

		// Fireball and IRitual only name the interface through an alias from another file, which also decides whether
		// Inferno and Summoning are found.
		Assert.Equal(
			[
				"Models.Fireball (net11.0): direct",
				"Models.Inferno (net11.0): through Models.Fireball (net11.0)",
				"Models.Summoning (net11.0): through Models.IRitual (net11.0)",
			],
			ImplementationText.Describe(await FindAsync(_loaded, s_contracts, "T:Contracts.ISpell"))
				.Where(static text => text.StartsWith("Models.", StringComparison.Ordinal)));
		Assert.Equal(
			["Models.Poison (net11.0): direct"],
			ImplementationText.Describe(await FindAsync(_loaded, s_contracts, "T:Contracts.IEffect`1")));
	}

	[Fact]
	public async Task Implementations_are_found_in_every_target_framework_of_a_project()
	{
		Assert.Equal(
			["Plugins.Amulet (net10.0): direct", "Plugins.Amulet (net11.0): direct"],
			ImplementationText.Describe(await FindAsync(_loaded, s_contracts, "T:Contracts.IUnrelated"))
				.Where(static text => text.StartsWith("Plugins.", StringComparison.Ordinal)));

		// Scroll gets the interface in a different way in each one.
		Assert.Equal(
			["Plugins.Scroll (net10.0): direct", "Plugins.Scroll (net11.0): through Contracts.ISpell (net10.0)"],
			ImplementationText.Describe(await FindAsync(_loaded, s_contracts, "T:Contracts.IAbility"))
				.Where(static text => text.StartsWith("Plugins.", StringComparison.Ordinal)));
	}

	[Fact]
	public async Task Implementations_stay_within_the_target_framework_of_the_interface()
	{
		ImplementationsResult net10 = await FindAsync(_loaded, s_pluginsNet10, "T:Plugins.ICharm");
		ImplementationsResult net11 = await FindAsync(_loaded, s_pluginsNet11, "T:Plugins.ICharm");

		// The project of the other two also depends on the older framework, through another project, but isn't compiled
		// against it.
		Assert.Equal(["Plugins.Amulet (net10.0): direct"], ImplementationText.Describe(net10));
		Assert.Equal(
			[
				"Models.Talisman (net11.0): direct",
				"Plugins.Amulet (net11.0): direct",
				"Models.Medallion (net11.0): through Plugins.Amulet (net11.0)",
			],
			ImplementationText.Describe(net11));
	}

	[Fact]
	public async Task Implementations_include_every_way_to_get_an_interface()
	{
		ImplementationsResult result = await FindAsync(_loaded, s_contracts, "T:Contracts.IAbility");

		// Poison names the same generic interface twice, with different type arguments.
		Assert.Equal(
			[
				"Contracts.IAbility.None (net10.0): direct",
				"Plugins.Scroll (net10.0): direct",
				"Models.Fireball (net11.0): through Contracts.ISpell (net10.0)",
				"Models.Inferno (net11.0): through Models.Fireball (net11.0)",
				"Models.Poison (net11.0): through Contracts.IEffect<T> (net10.0)",
				"Models.Summoning (net11.0): through Models.IRitual (net11.0)",
				"Plugins.Scroll (net11.0): through Contracts.ISpell (net10.0)",
			],
			ImplementationText.Describe(result));
		Assert.Equal(new SymbolIdentity(s_contracts, "T:Contracts.IAbility"), result.Type.Id);
		Assert.Equal("Interface", result.Type.Kind);
		Assert.Equal(0, result.LoadProblemCount);
	}

	[Fact]
	public async Task Interfaces_that_only_share_their_name_have_their_own_implementations()
	{
		Assert.Equal(
			["Contracts.Blessing (net10.0): direct"],
			ImplementationText.Describe(await FindAsync(_loaded, s_contracts, "T:Contracts.IEffect")));

		// Two projects declare an interface with this ID.
		Assert.Equal(
			["Models.Archive (net11.0): direct", "Models.Warehouse (net11.0): direct"],
			ImplementationText.Describe(await FindAsync(_loaded, s_contracts, "T:Contracts.IRepository`1")));
		Assert.Equal(
			["Models.Archive (net11.0): direct"],
			ImplementationText.Describe(await FindAsync(_loaded, s_legacyContracts, "T:Contracts.IRepository`1")));
	}

	[Fact]
	public async Task Implementations_of_an_interface_inside_a_generic_type_include_those_of_every_constructed_form()
	{
		Assert.Equal(
			["Contracts.IntGlyph (net10.0): direct", "Contracts.NestedGlyph<T> (net10.0): direct"],
			ImplementationText.Describe(await FindAsync(_loaded, s_contracts, "T:Contracts.Rune`1.IGlyph")));
	}

	[Fact]
	public async Task File_local_interfaces_have_only_the_implementations_that_come_from_their_own_file()
	{
		// A visible class can implement a file-local interface, and then other projects can derive from that class.
		Assert.Equal(
			["Contracts.Vault (net10.0): direct", "Models.BankVault (net11.0): through Contracts.Vault (net10.0)"],
			ImplementationText.Describe(await FindSecretAsync("Contracts/SecretsA.cs")));
		Assert.Equal(
			["Contracts.Safe (net10.0): direct"],
			ImplementationText.Describe(await FindSecretAsync("Contracts/SecretsB.cs")));

		Task<ImplementationsResult> FindSecretAsync(string file)
		{
			return SolutionQueries.FindImplementationsAsync(
				_loaded,
				new SymbolIdentity(s_contracts, "T:Contracts.ISecret", file),
				directOnly: false,
				maxResults: int.MaxValue,
				CancellationToken);
		}
	}

	[Fact]
	public async Task Every_implementation_can_be_passed_to_the_other_searches()
	{
		foreach (string documentationId in new[] { "T:Contracts.IAbility", "T:Contracts.IUnrelated", "T:Contracts.IEntity" })
		{
			ImplementationsResult result = await FindAsync(_loaded, s_contracts, documentationId);
			Assert.NotEmpty(result.Implementations);
			foreach (ImplementationSummary implementation in result.Implementations)
			{
				Assert.True(implementation.IsDirect || implementation.InheritedFrom.Count > 0, implementation.Type.Name);
				foreach (TypeSummary type in implementation.InheritedFrom.Prepend(implementation.Type))
				{
					TypeMembersResult members = await SolutionQueries.GetTypeMembersAsync(_loaded, type.Id, CancellationToken);
					Assert.Equivalent(type, members.Type, strict: true);
				}

				// Whatever brings the interface in has to implement or extend it itself.
				foreach (TypeSummary source in implementation.InheritedFrom)
				{
					ImplementationsResult through = await SolutionQueries.FindImplementationsAsync(
						_loaded,
						source.Id,
						directOnly: false,
						maxResults: int.MaxValue,
						CancellationToken);
					Assert.True(Assert.Single(through.Implementations, other => other.Type.Id == implementation.Type.Id).IsDirect);
				}
			}
		}
	}

	[Fact]
	public async Task Implementations_from_source_generators_are_the_same_after_every_load()
	{
		Assert.Empty(_generator.Problems);

		ImplementationsResult first = await FindAsync(_generator, s_models, "T:Models.IEntity");
		ImplementationsResult second = await FindAsync(_generatorAgain, s_models, "T:Models.IEntity");

		// A generator writes all of Refund, and the part of Quote with its base class.
		Assert.Equal(
			[
				"Models.Order",
				"Models.Invoice",
				"Models.PartialRefund",
				"Models.Quote",
				"Models.Refund",
			],
			first.Implementations.Select(static implementation => implementation.Type.Name));
		Assert.Equal(ImplementationText.Describe(first), ImplementationText.Describe(second));
		Assert.Equal(
			first.Implementations.SelectMany(static each => each.Type.Locations),
			second.Implementations.SelectMany(static each => each.Type.Locations));
		Assert.Equivalent(first, second, strict: true);
	}

	private static Task<ImplementationsResult> FindAsync(LoadedSolution loaded, ProjectIdentity project, string documentationId)
	{
		return SolutionQueries.FindImplementationsAsync(
			loaded,
			new SymbolIdentity(project, documentationId),
			directOnly: false,
			maxResults: int.MaxValue,
			CancellationToken);
	}
}
