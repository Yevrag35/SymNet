using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Tests the places of references against what the compiler binds every name in the source to, without any search of Roslyn.
/// </summary>
[Collection<InheritanceCollection>]
public sealed class ReferenceLocationTests
{
	private static readonly ProjectIdentity s_contracts = new("Contracts/Contracts.csproj", "net10.0");
	private static readonly ProjectIdentity s_legacyContracts = new("LegacyContracts/LegacyContracts.csproj", "net10.0");
	private static readonly ProjectIdentity s_pluginsNet10 = new("Plugins/Plugins.csproj", "net10.0");
	private static readonly ProjectIdentity s_pluginsNet11 = new("Plugins/Plugins.csproj", "net11.0");

	private readonly LoadedSolution _loaded;

	private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

	public ReferenceLocationTests(InheritanceCollection.LoadedSolutions solutions)
	{
		_loaded = solutions.Inheritance;
	}

	[Fact]
	public async Task References_are_every_place_where_the_compiler_binds_a_name_to_the_symbol()
	{
		(Dictionary<SymbolIdentity, SortedSet<string>> expected, HashSet<string> names) = await this.BindEveryNameAsync();
		Assert.True(expected.Count > 80, $"Only {expected.Count} symbols are named.");

		foreach (SymbolIdentity id in await this.GetSymbolsAsync())
		{
			ReferencesResult result = await this.FindAsync(id);

			// Operators, indexers, and some constructor calls don't have a name at their place, so there is nothing to compare.
			IEnumerable<string> named =
				from project in result.Projects
				from file in project.Files
				from container in file.Containers
				from reference in container.References
				let place = Describe(project.Project, file.File, reference.Line, reference.Column)
				where names.Contains(place)
				select place;

			Assert.Equal(expected.GetValueOrDefault(id, []), named.Order(StringComparer.Ordinal));
		}
	}

	[Fact]
	public async Task References_are_found_when_a_global_alias_names_the_type()
	{
		// Every alias is in another file than its uses.
		Assert.Equal(
			["Uses.cs:7", "Uses.cs:16", "Uses.cs:24"],
			(await this.DescribeAsync(s_contracts, "T:Contracts.IAction")).Where(static place => place.StartsWith("Uses.cs", StringComparison.Ordinal)));
		Assert.Equal(["AliasedUses.cs:8"], await this.DescribeAsync(s_contracts, "M:Contracts.MarkAttribute.#ctor(System.Int32)"));
		Assert.Equal(["AliasedUses.cs:15"], await this.DescribeAsync(s_contracts, "T:Contracts.Gear.Tooth"));
		Assert.Equal(["AliasedUses.cs:16"], await this.DescribeAsync(s_contracts, "M:Contracts.Gear.op_Addition(Contracts.Gear,Contracts.Gear)"));
		Assert.Equal(["AliasedUses.cs:18"], await this.DescribeAsync(s_contracts, "M:Contracts.Tools.Measure(Contracts.Gear)"));
	}

	[Fact]
	public async Task References_are_in_exactly_the_target_frameworks_that_make_them()
	{
		// Only the newer target framework of this project compiles the call.
		Assert.Equal(
			[s_pluginsNet11],
			(await this.FindAsync(new SymbolIdentity(s_contracts, "M:Contracts.IAction.Run(System.Int32)"))).Projects
				.Select(static project => project.Project)
				.Where(static project => project.Path == "Plugins/Plugins.csproj"));

		// Two projects each see another target framework of the one that declares this method.
		Assert.Equal(["Puppets.cs:8", "Actions.cs:29", "Actions.cs:48"], await this.DescribeAsync(s_pluginsNet10, "M:Plugins.Trick.Run(System.Int32)"));
		Assert.Equal(["Actions.cs:29", "Actions.cs:48"], await this.DescribeAsync(s_pluginsNet11, "M:Plugins.Trick.Run(System.Int32)"));
	}

	[Fact]
	public async Task References_to_a_member_from_a_file_that_two_projects_compile_are_kept_apart()
	{
		Assert.Equal(["AliasedUses.cs:30"], await this.DescribeAsync(s_contracts, "M:Contracts.Shared.Work"));
		Assert.Equal(["Puppets.cs:13", "AliasedUses.cs:31"], await this.DescribeAsync(s_legacyContracts, "M:Contracts.Shared.Work"));
	}

	[Fact]
	public async Task References_to_a_member_of_a_generic_extension_block_include_calls_to_its_static_form()
	{
		TypeMembersResult members = await SolutionQueries.GetTypeMembersAsync(
			_loaded,
			new SymbolIdentity(s_contracts, "T:Contracts.StoreExtensions"),
			CancellationToken);

		Assert.Equal(
			["AliasedUses.cs:23", "AliasedUses.cs:24"],
			await this.DescribeAsync(s_contracts, Assert.Single(members.Members).DocumentationId!));
	}

	private static string Describe(ProjectIdentity project, string file, int line, int column)
	{
		return $"{project} {file}:{line}:{column}";
	}

	private async Task<string[]> DescribeAsync(ProjectIdentity project, string documentationId)
	{
		return [
			.. from references in (await this.FindAsync(new SymbolIdentity(project, documentationId))).Projects
			   from file in references.Files
			   from container in file.Containers
			   from reference in container.References
			   select $"{Path.GetFileName(file.File)}:{reference.Line}"];
	}

	private Task<ReferencesResult> FindAsync(SymbolIdentity id)
	{
		return SolutionQueries.FindReferencesAsync(_loaded, id, int.MaxValue, includeUnresolved: false, CancellationToken);
	}

	/// <summary>
	/// Finds what every name in the solution refers to, one name after the other.
	/// </summary>
	/// <returns>The places that name each symbol, and the places of all names, whatever they refer to.</returns>
	private async Task<(Dictionary<SymbolIdentity, SortedSet<string>> Places, HashSet<string> Names)> BindEveryNameAsync()
	{
		Dictionary<SymbolIdentity, SortedSet<string>> places = [];
		HashSet<string> names = [];
		foreach (Project project in _loaded.Solution.Projects)
		{
			Compilation compilation = (await project.GetCompilationAsync(CancellationToken))!;
			foreach (SyntaxTree tree in compilation.SyntaxTrees)
			{
				SemanticModel model = compilation.GetSemanticModel(tree);
				SourceText text = await tree.GetTextAsync(CancellationToken);
				SyntaxNode root = await tree.GetRootAsync(CancellationToken);
				foreach (SimpleNameSyntax name in root.DescendantNodes(descendIntoTrivia: true).OfType<SimpleNameSyntax>())
				{
					if (name is IdentifierNameSyntax { IsVar: true })
					{
						continue;
					}

					LinePosition position = text.Lines.GetLinePosition(name.Identifier.SpanStart);
					string place = Describe(
						_loaded.GetIdentity(project),
						_loaded.GetFile(tree).Path,
						position.Line + 1,
						position.Character + 1);
					_ = names.Add(place);

					// A name in nameof can stand for every overload.
					SymbolInfo info = model.GetSymbolInfo(name, CancellationToken);
					List<ISymbol> symbols = info.Symbol is ISymbol only ? [only] : [.. info.CandidateSymbols];

					// The name of a type is also where its constructor is called.
					TypeSyntax type = name.AncestorsAndSelf().OfType<TypeSyntax>().Last(each => each.Span.End == name.Span.End);
					if (type.Parent is ObjectCreationExpressionSyntax or PrimaryConstructorBaseTypeSyntax
						&& model.GetSymbolInfo(type.Parent, CancellationToken).Symbol is ISymbol constructor)
					{
						symbols.Add(constructor);
					}

					foreach (ISymbol symbol in symbols)
					{
						// A call to an extension method on a value has a symbol of its own, without the first parameter.
						Add((symbol as IMethodSymbol)?.ReducedFrom ?? symbol, place);
						if (symbol is IMethodSymbol { MethodKind: MethodKind.Constructor })
						{
							Add(symbol.ContainingType, place);
						}
					}
				}
			}
		}

		return (places, names);

		void Add(ISymbol symbol, string place)
		{
			if (symbol is INamedTypeSymbol or IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol
				&& this.GetIdentity(FindExtensionMember(symbol)) is SymbolIdentity id)
			{
				if (!places.TryGetValue(id, out SortedSet<string>? known))
				{
					known = new SortedSet<string>(StringComparer.Ordinal);
					places.Add(id, known);
				}

				_ = known.Add(place);
			}
		}

		// The static form of an extension member is a method that the compiler adds to the class around the block.
		static ISymbol FindExtensionMember(ISymbol symbol)
		{
			return symbol is IMethodSymbol { IsImplicitlyDeclared: true, IsStatic: true }
				? symbol.ContainingType.GetTypeMembers()
					.SelectMany(static block => block.GetMembers())
					.OfType<IMethodSymbol>()
					.FirstOrDefault(member => SymbolEqualityComparer.Default.Equals(
						member.AssociatedExtensionImplementation?.OriginalDefinition,
						symbol.OriginalDefinition)) ?? symbol
				: symbol;
		}
	}

	private SymbolIdentity? GetIdentity(ISymbol symbol)
	{
		ISymbol definition = symbol.OriginalDefinition;
		INamedTypeSymbol type = definition as INamedTypeSymbol ?? definition.ContainingType;

		return _loaded.Solution.GetProject(definition.ContainingAssembly, CancellationToken) is Project project
			? new SymbolIdentity(
				_loaded.GetIdentity(project),
				definition.GetDocumentationCommentId()!,
				type.IsFileLocal ? _loaded.GetFile(type.Locations[0].SourceTree!).Path : null)
			: null;
	}

	private async Task<SymbolIdentity[]> GetSymbolsAsync()
	{
		HashSet<SymbolIdentity> symbols = [];
		foreach (Project project in _loaded.Solution.Projects)
		{
			Compilation compilation = (await project.GetCompilationAsync(CancellationToken))!;
			foreach (INamedTypeSymbol type in compilation.GetSymbolsWithName(static _ => true, SymbolFilter.Type).OfType<INamedTypeSymbol>())
			{
				_ = symbols.Add(this.GetIdentity(type)!);
				symbols.UnionWith(type.GetMembers()
					.Concat(type.GetTypeMembers().Where(static block => block.TypeKind == TypeKind.Extension).SelectMany(static block => block.GetMembers()))
					.Where(static member => !member.IsImplicitlyDeclared
						&& member is not (INamedTypeSymbol or IMethodSymbol { AssociatedSymbol: not null }))
					.Select(member => this.GetIdentity(member)!));
			}
		}

		return [.. symbols];
	}
}
