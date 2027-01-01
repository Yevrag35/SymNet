using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SymNet.Analysis;

public static partial class SolutionQueries
{
	/// <summary>
	/// Determines whether the names of two symbols allow a reference to one to count as a reference to the other.
	/// </summary>
	/// <param name="definition">The symbol that an ID refers to.</param>
	/// <param name="requested">The symbol that was asked about, as any project of the solution sees it.</param>
	/// <returns>
	/// <see langword="false"/> if <see cref="IsPartOf"/> is false for them in every project; otherwise, <see langword="true"/>.
	/// </returns>
	private static bool CanBePartOf(ISymbol definition, ISymbol requested)
	{
		return definition.Name == requested.Name || (definition is IMethodSymbol method
			&& (method.AssociatedSymbol?.Name == requested.Name
				|| (method.MethodKind == MethodKind.Constructor && method.ContainingType.Name == requested.Name)));
	}

	/// <summary>
	/// Finds the crefs in the source of a solution that are written as a documentation ID of something that the solution declares.
	/// </summary>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The crefs, in no particular order.</returns>
	private static async Task<ImmutableArray<IdCref>> FindAllIdCrefsAsync(
		LoadedSolution loaded,
		CancellationToken cancellationToken)
	{
		List<(Document Document, List<int> Positions)> matches = [];
		foreach (SearchedDocument source in await loaded.GetDocumentsAsync(cancellationToken).ConfigureAwait(false))
		{
			List<int>? positions = null;
			source.Crefs ??= FindCrefs(await source.Document.GetTextAsync(cancellationToken).ConfigureAwait(false));
			foreach (WrittenCref cref in source.Crefs)
			{
				if (cref.Text is null || IsSymbolId(cref.Text))
				{
					(positions ??= []).Add(cref.Position);
				}
			}

			if (positions is not null)
			{
				matches.Add((source.Document, positions));
			}
		}

		if (matches.Count == 0)
		{
			return [];
		}

		ConcurrentBag<(Document Document, int Start, OneOrListOf<ISymbol> Symbols)> found = [];
		await Parallel.ForEachAsync(matches, cancellationToken, async (match, token) =>
		{
			(Document document, List<int> positions) = match;
			SyntaxNode root = (await document.GetSyntaxRootAsync(token).ConfigureAwait(false))!;
			Compilation? compilation = null;
			foreach (int position in positions)
			{
				if (FindExactToken(root, position).Parent is not XmlTextAttributeSyntax { TextTokens: [SyntaxToken first, ..] } cref
					|| !IsIdCref(cref))
				{
					continue;
				}

				// A character reference in the ID is a token of its own.
				string id = cref.TextTokens.Count == 1
					? first.ValueText
					: string.Concat(cref.TextTokens.Select(static part => part.ValueText));
				compilation ??= (await document.Project.GetCompilationAsync(token).ConfigureAwait(false))!;
				OneOrListOf<ISymbol> symbols = FindById(compilation, id);
				if (symbols.Count > 0)
				{
					found.Add((document, first.SpanStart, symbols));
				}
			}
		}).ConfigureAwait(false);

		SymbolKeys keys = new(loaded, cancellationToken);
		ImmutableArray<IdCref>.Builder crefs = ImmutableArray.CreateBuilder<IdCref>();
		foreach ((Document document, int start, OneOrListOf<ISymbol> symbols) in found)
		{
			SymbolKey? only = null;
			bool isAmbiguous = false;
			bool isInSolution = false;
			foreach (ISymbol symbol in symbols)
			{
				SymbolKey key = keys.Get(symbol);
				only ??= key;
				isAmbiguous |= key != only;
				isInSolution |= key.Project is not null;
			}

			if (isInSolution)
			{
				crefs.Add(new IdCref(document, start, symbols, isAmbiguous));
			}
		}

		return crefs.ToImmutable();
	}

	/// <summary>
	/// Finds the types or members that a documentation ID in a comment can mean.
	/// </summary>
	/// <remarks>
	/// The compiler doesn't resolve an ID that someone wrote in place of a cref, or check that it exists. So everything that looks
	/// one up has to use this method, or else the documentation of a symbol and the references to one could disagree.
	/// </remarks>
	/// <param name="compilation">The compilation of the project that contains the comment.</param>
	/// <param name="id">The ID.</param>
	/// <returns>
	/// The types or members that the project declares or refers to. If there are several, nothing says which one is meant, because an
	/// unrelated one can have the same ID. The same one can be there twice.
	/// </returns>
	private static OneOrListOf<ISymbol> FindById(Compilation compilation, string id)
	{
		// The compiler leaves out an empty list of parameters, but not everyone who writes an ID does.
		if (id.EndsWith("()", StringComparison.Ordinal))
		{
			id = id[..^2];
		}

		OneOrListOf<ISymbol> symbols = default;
		foreach (ISymbol symbol in DocumentationCommentId.GetSymbolsForDeclarationId(id, compilation))
		{
			if (IsTypeOrMember(symbol) && CanMean(id, symbol))
			{
				symbols = symbols.Add(symbol);
			}
		}

		if (symbols.Count == 0 || GetAliasedAssemblies(compilation).Any())
		{
			foreach (ISymbol symbol in FindDeclaredSymbols(compilation, id, includeReferences: true))
			{
				if (IsTypeOrMember(symbol))
				{
					symbols = symbols.Add(symbol);
				}
			}
		}

		return symbols;
	}

	/// <summary>
	/// Finds the references to a type or a member in crefs that are written as a documentation ID.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Such a cref is ordinary text for the compiler, so Roslyn's search never finds it. The whole ID refers to one symbol. The
	/// types in it, such as the one that declares a member, don't count as references of their own.
	/// </para>
	/// <para>
	/// Only the first search takes time. It looks at every cref in the solution, and <paramref name="loaded"/> keeps those that are
	/// an ID. Most solutions have none.
	/// </para>
	/// </remarks>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="owner">The project that declares the symbol.</param>
	/// <param name="id">The identity of the type or the member.</param>
	/// <param name="symbol">The type or the member.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The references, in no particular order.</returns>
	private static async Task<IReadOnlyCollection<AdditionalReference>> FindIdReferencesAsync(
		LoadedSolution loaded,
		Project owner,
		SymbolIdentity id,
		ISymbol symbol,
		CancellationToken cancellationToken)
	{
		if (loaded.IdCrefs.IsDefault)
		{
			loaded.IdCrefs = await FindAllIdCrefsAsync(loaded, cancellationToken).ConfigureAwait(false);
		}

		// What a symbol is to other projects takes much longer to find out than its name, which rules out nearly every search.
		List<IdCref>? matches = null;
		foreach (IdCref cref in loaded.IdCrefs)
		{
			foreach (ISymbol candidate in cref.Symbols)
			{
				if (CanBePartOf(candidate, symbol))
				{
					(matches ??= []).Add(cref);
					break;
				}
			}
		}

		// That includes every search for an extension block, which doesn't have a name.
		if (matches is null)
		{
			return [];
		}

		// An ID can name anything, whether or not the code around it can access that.
		Dictionary<ProjectId, ISymbol> requested =
			await FindInDependentProjectsAsync(loaded, owner, id, symbol, cancellationToken).ConfigureAwait(false);
		requested.Add(owner.Id, symbol);

		List<AdditionalReference> references = [];
		foreach (IdCref cref in matches)
		{
			if (!requested.TryGetValue(cref.Document.Project.Id, out ISymbol? target))
			{
				continue;
			}

			foreach (ISymbol candidate in cref.Symbols)
			{
				if (IsPartOf(candidate, target))
				{
					references.Add(new AdditionalReference(
						cref.Document,
						cref.Start,
						id,
						ReferenceUsage.Documentation,
						IsImplicit: false,
						cref.IsAmbiguous));
					break;
				}
			}
		}

		return references;
	}

	/// <summary>
	/// Determines whether an attribute of a documentation comment is a cref that is written as an ID.
	/// </summary>
	/// <param name="attribute">The attribute. The compiler has a syntax of its own for every other cref.</param>
	/// <returns><see langword="true"/> if it is; otherwise, <see langword="false"/>.</returns>
	private static bool IsIdCref(XmlTextAttributeSyntax attribute)
	{
		return attribute.Name is { Prefix: null, LocalName.ValueText: "cref" };
	}

	/// <summary>
	/// Determines whether text starts like the documentation ID of a type or a member.
	/// </summary>
	/// <param name="text">The text.</param>
	/// <returns>
	/// <see langword="false"/> if it is the ID of a namespace, or one that only another tool knows, or not an ID at all; otherwise,
	/// <see langword="true"/>.
	/// </returns>
	private static bool IsSymbolId(string text)
	{
		return text is ['T' or 'M' or 'P' or 'F' or 'E', ':', ..];
	}

	/// <summary>
	/// Determines whether a symbol is something that documentation is about.
	/// </summary>
	/// <param name="symbol">The symbol that a cref refers to.</param>
	/// <returns>
	/// <see langword="false"/> if it is a namespace, a type parameter, an extension block, or a type that doesn't exist; otherwise,
	/// <see langword="true"/>.
	/// </returns>
	private static bool IsTypeOrMember(ISymbol symbol)
	{
		return symbol is INamedTypeSymbol { TypeKind: not (TypeKind.Error or TypeKind.Extension) }
			or IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol;
	}
}
