using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Tests which part of the implementations a search returns, and that it always says how many there are.
/// </summary>
[Collection<InheritanceCollection>]
public sealed class ImplementationLimitTests
{
	private static readonly ProjectIdentity s_contracts = new("Contracts/Contracts.csproj", "net10.0");

	private readonly LoadedSolution _loaded;

	public ImplementationLimitTests(InheritanceCollection.LoadedSolutions solutions)
	{
		_loaded = solutions.Inheritance;
	}

	[Theory]
	[InlineData("T:Contracts.Entity", 23, 3)]
	[InlineData("T:Contracts.IEntity", 11, 3)]
	[InlineData("T:Contracts.IUnrelated", 8, 4)]
	[InlineData("T:Contracts.IAbility", 7, 2)]
	[InlineData("T:Contracts.Base`1", 5, 4)]
	public async Task Every_limit_returns_the_start_of_the_same_list_and_the_same_totals(string documentationId, int total, int totalDirect)
	{
		ImplementationsResult all = await this.FindAsync(documentationId, directOnly: false, int.MaxValue);
		string[] every = ImplementationText.Describe(all);
		Assert.Equal(total, every.Length);

		// The direct ones come first, and both parts are in the order of the names.
		Assert.Equal(
			all.Implementations
				.OrderByDescending(static each => each.IsDirect)
				.ThenBy(static each => each.Type.Name, StringComparer.Ordinal)
				.ThenBy(static each => each.Type.Id.Project.ToString(), StringComparer.Ordinal)
				.ThenBy(static each => each.Type.Id.SourceFile, StringComparer.Ordinal),
			all.Implementations);

		for (int limit = 1; limit <= total + 1; limit++)
		{
			ImplementationsResult first = await this.FindAsync(documentationId, directOnly: false, limit);
			ImplementationsResult direct = await this.FindAsync(documentationId, directOnly: true, limit);

			Assert.Equal(every.Take(limit), ImplementationText.Describe(first));
			Assert.Equal(every.Take(Math.Min(limit, totalDirect)), ImplementationText.Describe(direct));
			Assert.All(direct.Implementations, static each => Assert.True(each.IsDirect));
			foreach (ImplementationsResult result in new[] { all, first, direct })
			{
				Assert.Equal((total, totalDirect), (result.TotalImplementations, result.TotalDirect));
				Assert.Equal(documentationId, result.Type.Id.DocumentationId);
			}
		}
	}

	[Fact]
	public async Task The_totals_say_when_all_implementations_are_indirect()
	{
		ImplementationsResult direct = await this.FindAsync("T:Contracts.IPower", directOnly: true, maxResults: 50);
		ImplementationsResult all = await this.FindAsync("T:Contracts.IPower", directOnly: false, maxResults: 50);

		// Without the totals, this would look the same as an interface that nothing implements.
		Assert.Empty(direct.Implementations);
		Assert.Equal((1, 0), (direct.TotalImplementations, direct.TotalDirect));
		Assert.Equal(["Contracts.Halo (net10.0): through Contracts.IAura (net10.0)"], ImplementationText.Describe(all));
	}

	[Fact]
	public async Task A_direct_implementation_still_says_what_else_brings_the_interface()
	{
		ImplementationsResult direct = await this.FindAsync("T:Contracts.IEntity", directOnly: true, maxResults: 50);

		Assert.Contains("Models.Reseller (net11.0): direct, through Models.Customer (net11.0)", ImplementationText.Describe(direct));
	}

	[Fact]
	public async Task A_sealed_class_has_no_derived_classes_to_count()
	{
		ImplementationsResult result = await this.FindAsync("T:Contracts.Warrior", directOnly: false, maxResults: 50);

		Assert.Empty(result.Implementations);
		Assert.Equal((0, 0), (result.TotalImplementations, result.TotalDirect));
	}

	[Theory]
	[InlineData(0)]
	[InlineData(-1)]
	public async Task A_limit_below_one_is_an_error(int maxResults)
	{
		AnalysisException exception = await Assert.ThrowsAsync<AnalysisException>(() =>
			this.FindAsync("T:Contracts.IEntity", directOnly: false, maxResults));

		Assert.Equal("The maximum number of results must be at least one.", exception.Message);
	}

	private Task<ImplementationsResult> FindAsync(string documentationId, bool directOnly, int maxResults)
	{
		return SolutionQueries.FindImplementationsAsync(
			_loaded,
			new SymbolIdentity(s_contracts, documentationId),
			directOnly,
			maxResults,
			TestContext.Current.CancellationToken);
	}
}
