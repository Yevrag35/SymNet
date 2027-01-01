using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Tests the references to members that the compiler uses for list patterns and the slices in them.
/// </summary>
[Collection<InheritanceCollection>]
public sealed class ListPatternTests
{
	private static readonly ProjectIdentity s_contracts = new("Contracts/Contracts.csproj", "net10.0");
	private static readonly ProjectIdentity s_models = new("Models/Models.csproj", "net11.0");

	private readonly LoadedSolution _loaded;

	public ListPatternTests(InheritanceCollection.LoadedSolutions solutions)
	{
		_loaded = solutions.Inheritance;
	}

	[Fact]
	public async Task Members_are_used_exactly_where_running_the_pattern_uses_them()
	{
		SortedSet<string> expected = new(StringComparer.Ordinal);
		HashSet<string> members = [];
		int patterns = 0;
		await ImplicitIndexingTests.RunContractsAsync(_loaded, contracts =>
		{
			foreach (MethodInfo use in ImplicitIndexingTests.GetUses(contracts, "Contracts.GaugeUses"))
			{
				// Code can stop at the first part that doesn't match, so each pattern needs lists that it gets to the end of.
				Type type = Assert.Single(use.GetParameters()).ParameterType;
				HashSet<string> used = [];
				for (int length = 0; length <= 4; length++)
				{
					for (int first = 0; first <= 2; first++)
					{
						_ = use.Invoke(null, [Activator.CreateInstance(type, length, first, used)!]);
					}
				}

				patterns++;
				members.UnionWith(used);
				expected.UnionWith(used.Select(member => $"{use.Name}: {member}"));
			}
		});

		// The int indexer of this class is never chosen, because it has one for an index.
		const string UNUSED = "P:Contracts.Dial.Item(System.Int32)";
		Assert.DoesNotContain(UNUSED, members);
		Assert.Equal(18, members.Count);

		SortedSet<string> actual = new(StringComparer.Ordinal);
		foreach (string member in members.Append(UNUSED))
		{
			ReferencesResult result = await this.FindAsync(s_contracts, member);
			actual.UnionWith(
				from project in result.Projects
				from file in project.Files
				from container in file.Containers
				where container.DocumentationId is not null
					&& container.DocumentationId.StartsWith("M:Contracts.GaugeUses.", StringComparison.Ordinal)
				select $"{container.DocumentationId!.Split('.')[2].Split('(')[0]}: {member}");
		}

		Assert.Equal(78, patterns);
		Assert.Equal([], expected.Except(actual));
		Assert.Equal([], actual.Except(expected));
	}

	[Theory]
	[InlineData(
		"P:Contracts.Gauge.Length",
		"11:4 Read: [] => \"empty\",",
		"12:4 Read: [1, 2, ..] => \"start\",",
		"13:4 Read: [_, .. var rest] => $\"{rest.Size}\",",
		"20:24 Read: if (any is Gauge and [.., 3]",
		"30:6 Read: [4],")]
	[InlineData(
		"P:Contracts.Gauge.Item(System.Int32)",
		"12:4 Read: [1, 2, ..] => \"start\",",
		"20:24 Read: if (any is Gauge and [.., 3]",
		"30:6 Read: [4],")]
	[InlineData("M:Contracts.Gauge.Slice(System.Int32,System.Int32)", "13:8 Call: [_, .. var rest] => $\"{rest.Size}\",")]
	[InlineData("P:Contracts.Dial.Length", "21:15 Read: && dial is [.. { Size: 2 }, _])")]
	[InlineData("P:Contracts.Dial.Item(System.Index)")]
	[InlineData("P:Contracts.Dial.Item(System.Range)", "21:16 Read: && dial is [.. { Size: 2 }, _])")]
	[InlineData("P:Contracts.Shelf.Count", "29:9 Read: and [")]
	[InlineData("P:Contracts.Shelf.Item(System.Int32)", "29:9 Read: and [")]
	[InlineData("P:Contracts.Beam.Count", "39:15 Read: _ = beam is [5, .. var rest] && rest is not null;")]
	public async Task Uses_are_implicit_and_at_the_pattern_or_its_slice(string documentationId, params string[] expected)
	{
		Assert.Equal(expected, GetUsesInModels(await this.FindAsync(s_contracts, documentationId)));
	}

	[Fact]
	public async Task Extension_members_are_used_where_the_type_does_not_have_its_own()
	{
		TypeMembersResult members = await SolutionQueries.GetTypeMembersAsync(
			_loaded,
			new SymbolIdentity(s_models, "T:Models.TapeExtensions"),
			TestContext.Current.CancellationToken);
		List<string> uses = [];
		foreach (MemberSummary member in members.Members)
		{
			if (member.ExtensionBlock?.Contains("Beam") == true)
			{
				uses.AddRange(GetUsesInModels(await this.FindAsync(s_models, member.DocumentationId!)));
			}
		}

		Assert.Equal(
			[
				"39:15 Read: _ = beam is [5, .. var rest] && rest is not null;",
				"39:19 Call: _ = beam is [5, .. var rest] && rest is not null;",
			],
			uses);
	}

	private static string[] GetUsesInModels(ReferencesResult result)
	{
		return [
			.. from project in result.Projects
			   from file in project.Files
			   where file.File == "Models/Patterns.cs"
			   from container in file.Containers
			   from reference in container.References
			   let flag = reference.IsImplicit ? "" : "not implicit "
			   select $"{flag}{reference.Line}:{reference.Column} {reference.Usage}: {reference.Text}"];
	}

	private Task<ReferencesResult> FindAsync(ProjectIdentity project, string documentationId)
	{
		return SolutionQueries.FindReferencesAsync(
			_loaded,
			new SymbolIdentity(project, documentationId),
			int.MaxValue,
			includeUnresolved: false,
			TestContext.Current.CancellationToken);
	}
}
