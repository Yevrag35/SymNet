using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Tests how implementations say where they get the interface, including across a project reference to an older framework
/// and from source generators.
/// </summary>
[Collection<InheritanceCollection>]
public sealed class ImplementationInheritanceTests
{
	private static readonly ProjectIdentity s_contracts = new("Contracts/Contracts.csproj", "net10.0");
	private static readonly ProjectIdentity s_legacyContracts = new("LegacyContracts/LegacyContracts.csproj", "net10.0");
	private static readonly ProjectIdentity s_models = new("Models/Models.csproj", "net11.0");

	private readonly InheritanceCollection.LoadedSolutions _solutions;

	private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

	public ImplementationInheritanceTests(InheritanceCollection.LoadedSolutions solutions)
	{
		_solutions = solutions;
	}

	[Fact]
	public async Task Implementations_say_whether_they_are_direct_and_where_else_they_come_from()
	{
		LoadedSolution loaded = _solutions.Inheritance;
		Assert.Empty(loaded.Problems);

		ImplementationsResult result = await SolutionQueries.FindImplementationsAsync(
			loaded,
			new SymbolIdentity(s_contracts, "T:Contracts.IEntity"),
			directOnly: false,
			maxResults: int.MaxValue,
			CancellationToken);

		Assert.Equal(
			[
				"Models.Customer: direct",
				"Models.Repository<T>: direct",
				"Models.Reseller: direct, inherited from Class Models.Customer",
				"Models.Archive: inherited from Interface Contracts.IRepository<T>, Interface Contracts.IRepository<T>",
				"Models.CreditNote: inherited from Class Models.Invoice, Interface Contracts.ITrackedEntity",
				"Models.CustomerRepository: inherited from Class Models.Repository<T>",
				"Models.GoldCustomer: inherited from Class Models.PremiumCustomer",
				"Models.Invoice: inherited from Interface Contracts.IAuditedEntity",
				"Models.Payment: inherited from Interface Contracts.ITrackedEntity",
				"Models.PremiumCustomer: inherited from Class Models.Customer",
				"Models.Warehouse: inherited from Interface Contracts.IRepository<T>",
			],
			result.Implementations.Select(static implementation => Describe(implementation)));

		// Two projects declare an interface with this name, so these are different ones.
		ImplementationSummary archive = Assert.Single(
			result.Implementations,
			static implementation => implementation.Type.Name == "Models.Archive");
		Assert.Equal(
			[
				new SymbolIdentity(s_contracts, "T:Contracts.IRepository`1"),
				new SymbolIdentity(s_legacyContracts, "T:Contracts.IRepository`1"),
			],
			archive.InheritedFrom.Select(static type => type.Id));

		// The identities have to be ones that the other tools accept.
		TypeSummary[] sources = [.. result.Implementations.SelectMany(static implementation => implementation.InheritedFrom)];
		Assert.Contains(sources, static source => source.Id == new SymbolIdentity(s_contracts, "T:Contracts.IAuditedEntity"));
		Assert.Contains(sources, static source => source.Id == new SymbolIdentity(s_models, "T:Models.Repository`1"));
		foreach (TypeSummary source in sources)
		{
			TypeMembersResult members = await SolutionQueries.GetTypeMembersAsync(loaded, source.Id, CancellationToken);
			Assert.Equivalent(source, members.Type, strict: true);
		}
	}

	[Fact]
	public async Task Where_an_implementation_comes_from_is_in_the_same_order_after_every_load()
	{
		// The base class comes first, although its name doesn't.
		string[] expected =
		[
			"Models.Order",
			"Models.IApproved",
			"Models.IArchived",
			"Models.IAudited",
			"Models.IShipped",
			"Models.ITracked",
			"Models.IVersioned",
		];

		string[] first = await FindSourcesAsync(_solutions.Generator);
		string[] second = await FindSourcesAsync(_solutions.GeneratorAgain);

		Assert.Equal(expected, first);
		Assert.Equal(expected, second);
		Assert.Equal(first, second);

		static async Task<string[]> FindSourcesAsync(LoadedSolution loaded)
		{
			Assert.Empty(loaded.Problems);

			ImplementationsResult result = await SolutionQueries.FindImplementationsAsync(
				loaded,
				new SymbolIdentity(new ProjectIdentity("Models/Models.csproj", "net11.0"), "T:Models.IEntity"),
				directOnly: false,
				maxResults: int.MaxValue,
				CancellationToken);
			ImplementationSummary invoice = Assert.Single(
				result.Implementations,
				static implementation => implementation.Type.Name == "Models.Invoice");

			return [.. invoice.InheritedFrom.Select(static type => type.Name)];
		}
	}

	private static string Describe(ImplementationSummary implementation)
	{
		List<string> ways = [];
		if (implementation.IsDirect)
		{
			ways.Add("direct");
		}

		if (implementation.InheritedFrom.Count > 0)
		{
			ways.Add($"inherited from {string.Join(", ", implementation.InheritedFrom.Select(static type => $"{type.Kind} {type.Name}"))}");
		}

		return $"{implementation.Type.Name}: {string.Join(", ", ways)}";
	}
}
