using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Tests how implementations say where they get the interface, across a project reference to an older framework.
/// </summary>
public sealed class ImplementationInheritanceTests
{
	private static readonly ProjectIdentity s_contracts = new("Contracts/Contracts.csproj", "net10.0");
	private static readonly ProjectIdentity s_models = new("Models/Models.csproj", "net11.0");

	private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Implementations_say_whether_they_are_direct_and_where_else_they_come_from()
	{
		await FixtureSolutions.RestoreAsync(FixtureSolutions.Inheritance, CancellationToken);
		using LoadedSolution loaded = await LoadedSolution.LoadAsync(FixtureSolutions.Inheritance, CancellationToken);
		Assert.Empty(loaded.Problems);

		ImplementationsResult result = await SolutionQueries.FindImplementationsAsync(
			loaded,
			new SymbolIdentity(s_contracts, "T:Contracts.IEntity"),
			CancellationToken);

		Assert.Equal(
			[
				"Models.CreditNote: inherited from Class Models.Invoice, Interface Contracts.ITrackedEntity",
				"Models.Customer: direct",
				"Models.CustomerRepository: inherited from Class Models.Repository<T>",
				"Models.GoldCustomer: inherited from Class Models.PremiumCustomer",
				"Models.Invoice: inherited from Interface Contracts.IAuditedEntity",
				"Models.Payment: inherited from Interface Contracts.ITrackedEntity",
				"Models.PremiumCustomer: inherited from Class Models.Customer",
				"Models.Repository<T>: direct",
				"Models.Reseller: direct, inherited from Class Models.Customer",
			],
			result.Implementations.Select(static implementation => Describe(implementation)));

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
