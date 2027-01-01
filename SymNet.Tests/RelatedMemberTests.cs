using System.Text.Json;
using Microsoft.CodeAnalysis;
using SymNet.Analysis;
using SymNet.Mcp;

namespace SymNet.Tests;

/// <summary>
/// Tests which members are related to another one through inheritance, in every kind of declaration that can hide or confuse
/// them.
/// </summary>
[Collection<InheritanceCollection>]
public sealed class RelatedMemberTests
{
	private static readonly ProjectIdentity s_contracts = new("Contracts/Contracts.csproj", "net10.0");
	private static readonly ProjectIdentity s_legacyContracts = new("LegacyContracts/LegacyContracts.csproj", "net10.0");
	private static readonly ProjectIdentity s_models = new("Models/Models.csproj", "net11.0");
	private static readonly ProjectIdentity s_pluginsNet10 = new("Plugins/Plugins.csproj", "net10.0");
	private static readonly ProjectIdentity s_pluginsNet11 = new("Plugins/Plugins.csproj", "net11.0");

	private readonly LoadedSolution _loaded;

	private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

	public RelatedMemberTests(InheritanceCollection.LoadedSolutions solutions)
	{
		_loaded = solutions.Inheritance;
	}

	[Fact]
	public async Task Related_members_are_found_when_a_global_alias_names_the_type_and_in_every_target_framework()
	{
		Assert.Empty(_loaded.Problems);

		// Heist, Motor, and Raid only name the type through an alias from another file. Motor doesn't declare the method itself,
		// but gets it from Engine. The classes of the project with two target frameworks are there once for each.
		Assert.Equal(
			[
				"ImplementedBy M:Contracts.ActionBase.Run(System.Int32) (Contracts net10.0)",
				"ImplementedBy M:Contracts.Engine.Run(System.Int32) (Contracts net10.0)",
				"ImplementedBy M:Contracts.IQuickAction.Contracts#IAction#Run(System.Int32) (Contracts net10.0)",
				"ImplementedBy M:Models.Heist.Run(System.Int32) (Models net11.0)",
				"ImplementedBy M:Plugins.Trick.Run(System.Int32) (Plugins net10.0)",
				"ImplementedBy M:Plugins.Trick.Run(System.Int32) (Plugins net11.0)",
				"OverriddenBy M:Contracts.Puppet.Run(System.Int32) (LegacyContracts net10.0)",
				"OverriddenBy M:Contracts.Sprint.Run(System.Int32) (Contracts net10.0)",
				"OverriddenBy M:Contracts.Walk.Run(System.Int32) (Contracts net10.0)",
				"OverriddenBy M:Models.Encore.Run(System.Int32) (Models net11.0)",
				"OverriddenBy M:Models.Raid.Run(System.Int32) (Models net11.0)",
				"OverriddenBy M:Plugins.Jog.Run(System.Int32) (Plugins net10.0)",
				"OverriddenBy M:Plugins.Stunt.Run(System.Int32) (Plugins net10.0)",
				"OverriddenBy M:Plugins.Jog.Run(System.Int32) (Plugins net11.0)",
				"OverriddenBy M:Plugins.Stunt.Run(System.Int32) (Plugins net11.0)",
			],
			await this.DescribeAsync(s_contracts, "M:Contracts.IAction.Run(System.Int32)"));
	}

	[Theory]
	[InlineData("P:Contracts.ActionBase.Cost", "P:Contracts.IAction.Cost", "P:Contracts.Sprint.Cost", "P:Models.Raid.Cost")]
	[InlineData(
		"P:Contracts.ActionBase.Item(System.Int32)",
		"P:Contracts.IAction.Item(System.Int32)",
		"P:Models.Raid.Item(System.Int32)")]
	[InlineData("E:Contracts.ActionBase.Done", "E:Contracts.IAction.Done", "E:Models.Raid.Done")]
	public async Task Related_properties_indexers_and_events_are_found(string documentationId, string implements, params string[] overriddenBy)
	{
		string[] related = await this.DescribeAsync(s_contracts, documentationId);

		Assert.Equal(
			[$"Implements {implements}", .. overriddenBy.Select(static id => $"OverriddenBy {id}")],
			related.Select(static text => text[..text.IndexOf(" (", StringComparison.Ordinal)]));
	}

	[Fact]
	public async Task Related_members_stay_within_the_target_framework_of_the_member()
	{
		// Each of the two other projects is compiled against another target framework of this one.
		Assert.Equal(
			[
				"Overrides M:Plugins.Trick.Run(System.Int32) (Plugins net10.0)",
				"Implements M:Contracts.IAction.Run(System.Int32) (Contracts net10.0)",
				"OverriddenBy M:Contracts.Puppet.Run(System.Int32) (LegacyContracts net10.0)",
			],
			await this.DescribeAsync(s_pluginsNet10, "M:Plugins.Stunt.Run(System.Int32)"));
		Assert.Equal(
			[
				"Overrides M:Plugins.Trick.Run(System.Int32) (Plugins net11.0)",
				"Implements M:Contracts.IAction.Run(System.Int32) (Contracts net10.0)",
				"OverriddenBy M:Models.Encore.Run(System.Int32) (Models net11.0)",
			],
			await this.DescribeAsync(s_pluginsNet11, "M:Plugins.Stunt.Run(System.Int32)"));
	}

	[Fact]
	public async Task A_member_can_implement_an_interface_that_only_a_derived_class_names()
	{
		// The project of these two classes doesn't reference the one with the interface. A class in a third project connects them,
		// but only for the newer target framework.
		Assert.Equal(
			[
				"Implements M:Plugins.IStartable.Start (Plugins net11.0)",
				"OverriddenBy M:Contracts.TurboEngine.Start (Contracts net10.0)",
			],
			await this.DescribeAsync(s_contracts, "M:Contracts.Engine.Start"));
		Assert.Equal(
			[
				"ImplementedBy M:Contracts.Engine.Start (Contracts net10.0)",
				"OverriddenBy M:Contracts.TurboEngine.Start (Contracts net10.0)",
			],
			await this.DescribeAsync(s_pluginsNet11, "M:Plugins.IStartable.Start"));
		Assert.Empty(await this.DescribeAsync(s_pluginsNet10, "M:Plugins.IStartable.Start"));

		// The class that declares this one is from .NET.
		Assert.Equal(
			["ImplementedBy M:System.Collections.Generic.List`1.Add(`0) (outside the solution)"],
			await this.DescribeAsync(s_models, "M:Models.IBag.Add(System.Int32)"));
	}

	[Fact]
	public async Task The_nearest_overridden_member_comes_first()
	{
		Assert.Equal(
			[
				"Overrides M:Contracts.Walk.Run(System.Int32) (Contracts net10.0)",
				"Overrides M:Contracts.ActionBase.Run(System.Int32) (Contracts net10.0)",
				"Implements M:Contracts.IAction.Run(System.Int32) (Contracts net10.0)",
			],
			await this.DescribeAsync(s_contracts, "M:Contracts.Sprint.Run(System.Int32)"));

		// This one only has the same name.
		Assert.Empty(await this.DescribeAsync(s_contracts, "M:Contracts.ActionBase.Run"));
	}

	[Fact]
	public async Task An_interface_member_with_its_own_implementation_is_not_related_to_itself()
	{
		Assert.Equal(
			["ImplementedBy M:Models.Heist.Stop (Models net11.0)"],
			await this.DescribeAsync(s_contracts, "M:Contracts.IAction.Stop"));
		Assert.Equal(
			["Implements M:Contracts.IAction.Run(System.Int32) (Contracts net10.0)"],
			await this.DescribeAsync(s_contracts, "M:Contracts.IQuickAction.Contracts#IAction#Run(System.Int32)"));
	}

	[Fact]
	public async Task Members_of_generic_types_are_related_for_every_list_of_type_arguments()
	{
		Assert.Equal(
			[
				"ImplementedBy M:Contracts.Mailbox.Contracts#IReceiver{System#String}#Receive(System.String) (Contracts net10.0)",
				"ImplementedBy M:Contracts.Mailbox.Receive(System.Int32) (Contracts net10.0)",
			],
			await this.DescribeAsync(s_contracts, "M:Contracts.IReceiver`1.Receive(`0)"));
		Assert.Equal(
			[
				"OverriddenBy M:Contracts.NumberStore.Keep(System.Int32) (Contracts net10.0)",
				"OverriddenBy M:Models.CopperStore.Keep(System.Int32) (Models net11.0)",
			],
			await this.DescribeAsync(s_contracts, "M:Contracts.Store`1.Keep(`0)"));
		Assert.Equal(
			["Overrides M:Contracts.Store`1.Keep(`0) (Contracts net10.0)"],
			await this.DescribeAsync(s_models, "M:Models.CopperStore.Keep(System.Int32)"));
		Assert.Equal(
			["ImplementedBy M:Contracts.Coin.Make (Contracts net10.0)"],
			await this.DescribeAsync(s_contracts, "M:Contracts.IMaker`1.Make"));
	}

	[Fact]
	public async Task Members_that_only_share_their_id_have_their_own_related_members()
	{
		// Both projects compile the same file, and a third one derives from the class of each.
		Assert.Equal(
			["OverriddenBy M:Models.SharedModel.Work (Models net11.0)"],
			await this.DescribeAsync(s_contracts, "M:Contracts.Shared.Work"));
		Assert.Equal(
			[
				"OverriddenBy M:Contracts.SharedPuppet.Work (LegacyContracts net10.0)",
				"OverriddenBy M:Models.LegacySharedModel.Work (Models net11.0)",
			],
			await this.DescribeAsync(s_legacyContracts, "M:Contracts.Shared.Work"));

		// The interfaces are local to a file, but the classes aren't.
		Assert.Equal(
			[
				"Overrides M:Contracts.Vault.Tell (Contracts net10.0)",
				"Implements M:Contracts.ISecret.Tell (Contracts net10.0) in Contracts/SecretsA.cs",
			],
			await this.DescribeAsync(s_models, "M:Models.BankVault.Tell"));
		Assert.Equal(
			["Implements M:Contracts.ISecret.Tell (Contracts net10.0) in Contracts/SecretsB.cs"],
			await this.DescribeAsync(s_contracts, "M:Contracts.Safe.Tell"));
	}

	[Fact]
	public async Task Overrides_that_the_compiler_adds_are_included()
	{
		string[] related = await this.DescribeAsync(s_contracts, "M:Contracts.Note.ToString");

		Assert.Equal("OverriddenBy M:Contracts.Memo.ToString (Contracts net10.0)", related[^1]);
	}

	[Fact]
	public async Task Relations_are_the_same_from_both_sides_and_after_every_load()
	{
		using LoadedSolution again = await LoadedSolution.LoadAsync(FixtureSolutions.Inheritance, CancellationToken);

		Dictionary<string, string> opposites = new()
		{
			["Implements"] = "ImplementedBy",
			["ImplementedBy"] = "Implements",
			["Overrides"] = "OverriddenBy",
		};
		int compared = 0;
		foreach (SymbolIdentity id in await this.GetMembersAsync())
		{
			IReadOnlyList<RelatedMembers> related = await FindAsync(_loaded, id);
			Assert.Equal(ToJson(related), ToJson(await FindAsync(again, id)));

			foreach (RelatedMembers group in related)
			{
				if (group.Project is null || !opposites.TryGetValue(group.Relation, out string? opposite))
				{
					continue;
				}

				foreach (string documentationId in group.DocumentationIds)
				{
					// The member of an overridden class implements the interface, so the interface lists that one.
					IReadOnlyList<RelatedMembers> other = await FindAsync(
						_loaded,
						new SymbolIdentity(group.Project, documentationId, group.SourceFile));
					Assert.Contains(other, back =>
						(back.Relation == opposite || (opposite == "ImplementedBy" && back.Relation == "OverriddenBy"))
							&& back.Project == id.Project
							&& back.SourceFile == id.SourceFile
							&& back.DocumentationIds.Contains(id.DocumentationId));
					compared++;
				}
			}
		}

		Assert.True(compared > 80, $"Only {compared} relations were compared.");

		static string ToJson(IReadOnlyList<RelatedMembers> related)
		{
			return JsonSerializer.Serialize(related, SolutionTools.SerializerOptions);
		}
	}

	private async Task<string[]> DescribeAsync(ProjectIdentity project, string documentationId)
	{
		return [
			.. from related in await FindAsync(_loaded, new SymbolIdentity(project, documentationId))
			   from id in related.DocumentationIds
			   let place = related.Project is ProjectIdentity declaring
				   ? $"{Path.GetFileNameWithoutExtension(declaring.Path)} {declaring.TargetFramework}"
				   : "outside the solution"
			   select $"{related.Relation} {id} ({place}){(related.SourceFile is string file ? $" in {file}" : "")}"];
	}

	private static async Task<IReadOnlyList<RelatedMembers>> FindAsync(LoadedSolution loaded, SymbolIdentity id)
	{
		ReferencesResult result = await SolutionQueries.FindReferencesAsync(
			loaded,
			id,
			maxResults: 1,
			includeUnresolved: false,
			CancellationToken);

		return result.RelatedMembers!;
	}

	/// <summary>
	/// Gets the identities of the methods, properties, and events that every project declares in its source.
	/// </summary>
	private async Task<SymbolIdentity[]> GetMembersAsync()
	{
		List<SymbolIdentity> members = [];
		foreach (Project project in _loaded.Solution.Projects)
		{
			Compilation? compilation = await project.GetCompilationAsync(CancellationToken);
			members.AddRange(
				from type in compilation!.GetSymbolsWithName(static _ => true, SymbolFilter.Type).OfType<INamedTypeSymbol>()
				from member in type.GetMembers()
				where !member.IsImplicitlyDeclared
					&& member is IMethodSymbol { AssociatedSymbol: null } or IPropertySymbol or IEventSymbol
				select new SymbolIdentity(
					_loaded.GetIdentity(project),
					member.GetDocumentationCommentId()!,
					type.IsFileLocal ? _loaded.GetFile(type.Locations[0].SourceTree!).Path : null));
		}

		return [.. members];
	}
}
