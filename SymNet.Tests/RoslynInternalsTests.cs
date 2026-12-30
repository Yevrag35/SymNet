using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;
using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Tests that the Roslyn internals still exist and behave as SymNet expects.
/// </summary>
/// <remarks>
/// When one of these fails after an upgrade of the Roslyn packages, look at what Roslyn changed before anything else.
/// </remarks>
public sealed class RoslynInternalsTests
{
	private readonly Solution _solution;

	private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

	public RoslynInternalsTests(SampleSolutionFixture sample)
	{
		_solution = sample.Loaded.Solution;
	}

	[Fact]
	public async Task Member_search_does_not_go_back_down_to_other_implementations()
	{
		Compilation shapes = await this.GetCompilationAsync("Shapes(net11.0)");
		ISymbol area = shapes.GetTypeByMetadataName("Shapes.Circle")!.GetMembers("Area").Single();

		ImmutableArray<ReferencedSymbol> oneWay =
			await RoslynInternals.FindMemberReferencesAsync(area, _solution, CancellationToken);
		IEnumerable<ReferencedSymbol> everything =
			await SymbolFinder.FindReferencesAsync(area, _solution, CancellationToken);

		Assert.Contains("Shapes.IShape.Area", Names(oneWay));
		Assert.DoesNotContain("Shapes.Square.Area", Names(oneWay));

		// If this no longer holds, the public search might have become good enough to use.
		Assert.Contains("Shapes.Square.Area", Names(everything));

		static IEnumerable<string> Names(IEnumerable<ReferencedSymbol> groups)
		{
			return groups.Select(static group => group.Definition.ToDisplayString());
		}
	}

	[Fact]
	public async Task Member_search_finds_the_same_references_as_the_public_search()
	{
		int compared = 0;
		foreach (Project project in _solution.Projects)
		{
			Compilation compilation = (await project.GetCompilationAsync(CancellationToken))!;
			foreach (ISymbol member in compilation.GetSymbolsWithName(static _ => true, SymbolFilter.Member, CancellationToken))
			{
				ReferencedSymbol[] expected = [.. await SymbolFinder.FindReferencesAsync(member, _solution, CancellationToken)];
				ImmutableArray<ReferencedSymbol> actual =
					await RoslynInternals.FindMemberReferencesAsync(member, _solution, CancellationToken);

				Assert.Contains(actual, group => SymbolEqualityComparer.Default.Equals(group.Definition, member));
				foreach (ReferencedSymbol group in actual)
				{
					ReferencedSymbol match = Assert.Single(expected, candidate =>
						SymbolEqualityComparer.Default.Equals(candidate.Definition, group.Definition));
					Assert.Equal(Places(match), Places(group));
				}

				compared++;
			}
		}

		Assert.True(compared > 50, $"Only {compared} members were compared.");

		static IEnumerable<string> Places(ReferencedSymbol group)
		{
			return group.Locations
				.Select(static reference => $"{reference.Document.Project.Name} {reference.Location} {reference.IsImplicit}")
				.Order(StringComparer.Ordinal);
		}
	}

	[Fact]
	public async Task Written_references_are_told_apart_from_the_rest()
	{
		Compilation rendering = await this.GetCompilationAsync("Rendering");
		ISymbol limit = rendering.GetTypeByMetadataName("Rendering.Gauge")!.GetMembers("_limit").Single();

		ImmutableArray<ReferencedSymbol> groups =
			await RoslynInternals.FindMemberReferencesAsync(limit, _solution, CancellationToken);

		// The constructor sets the field, and a method below it reads the field.
		Assert.Equal(
			[true, false],
			groups.SelectMany(static group => group.Locations)
				.OrderBy(static reference => reference.Location.SourceSpan.Start)
				.Select(static reference => RoslynInternals.IsWrittenTo(reference)));
	}

	private async Task<Compilation> GetCompilationAsync(string projectName)
	{
		return (await _solution.Projects.Single(project => project.Name == projectName).GetCompilationAsync(CancellationToken))!;
	}
}
