using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using SymNet.Buffers;

namespace SymNet.Analysis;

public static partial class SolutionQueries
{
	/// <summary>
	/// Finds the places in a file that look like a cref.
	/// </summary>
	/// <param name="text">The text of the file.</param>
	/// <returns>The places, in order.</returns>
	private static WrittenCref[] FindCrefs(SourceText text)
	{
		if (text.Length < LARGE_FILE_LENGTH)
		{
			return FindCrefs(text.ToString());
		}

		// Roslyn keeps the text of a normal file in one string, but would have to create one for a file of this length.
		using PooledBuffer<char> buffer = new(text.Length);
		text.CopyTo(0, buffer.Array, 0, buffer.Length);

		return FindCrefs(buffer.Span);
	}

	/// <summary>
	/// Finds the places in text that look like a cref.
	/// </summary>
	/// <param name="text">The text.</param>
	/// <returns>The places, in order.</returns>
	private static WrittenCref[] FindCrefs(ReadOnlySpan<char> text)
	{
		const string ATTRIBUTE = "cref";

		List<WrittenCref>? crefs = null;
		int next = text.IndexOf(ATTRIBUTE, StringComparison.Ordinal);
		for (int start = 0; next >= 0; next = text[start..].IndexOf(ATTRIBUTE, StringComparison.Ordinal))
		{
			start += next + ATTRIBUTE.Length;

			// An attribute can continue on the next line, which starts with the characters of the comment.
			int quote = start;
			while (quote < text.Length && (text[quote] is '=' or '/' or '*' || char.IsWhiteSpace(text[quote])))
			{
				quote++;
			}

			if (quote == text.Length || text[quote] is not ('"' or '\''))
			{
				continue;
			}

			ReadOnlySpan<char> value = text[(quote + 1)..];
			int length = value.IndexOf(text[quote]);
			(crefs ??= []).Add(new WrittenCref(
				quote,
				length < 0 || value[..length].ContainsAny(s_respellings) ? null : value[..length].ToString()));
		}

		return crefs is null ? [] : [.. crefs];
	}

	/// <summary>
	/// Finds the references to a type or a member in documentation comments that Roslyn's search doesn't find.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Roslyn looks for an operator by the symbol that code uses it with, such as the plus sign, and never for a finalizer. So
	/// it misses a cref with the name in metadata, such as <c>op_Addition</c>, every cref to a conversion, and those to a few
	/// other operators, such as <see langword="true"/>. It also searches only the projects whose code can access a type or a
	/// member, but the compiler resolves a cref without regard to that. Anything else doesn't need this search, and it then
	/// returns without looking at any file.
	/// </para>
	/// <para>
	/// The text shows which crefs can contain the name. What they refer to is always the compiler's own answer. Looking for the
	/// name in the whole text would mostly find code, because nearly every file has the keywords that stand for an operator and
	/// an indexer. Only the first search that needs a file looks at its whole text, and <paramref name="loaded"/> keeps the crefs.
	/// </para>
	/// </remarks>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="owner">The project that declares the symbol.</param>
	/// <param name="id">The identity of the type or the member.</param>
	/// <param name="symbol">The type or the member.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The references, in no particular order. Roslyn's search can have found some of them too.</returns>
	private static async Task<IReadOnlyCollection<AdditionalReference>> FindDocumentationReferencesAsync(
		LoadedSolution loaded,
		Project owner,
		SymbolIdentity id,
		ISymbol symbol,
		CancellationToken cancellationToken)
	{
		// An extension block is a type without a name, so nothing refers to it.
		if (symbol is INamedTypeSymbol { TypeKind: TypeKind.Extension })
		{
			return [];
		}

		bool isAlwaysMissed = symbol is IMethodSymbol
		{
			MethodKind: MethodKind.Conversion or MethodKind.Destructor or MethodKind.UserDefinedOperator,
		};
		Accessibility accessibility = GetCrefAccessibility(symbol);
		Dictionary<ProjectId, ISymbol> requested =
			accessibility == Accessibility.Internal || (isAlwaysMissed && accessibility == Accessibility.Public)
				? await FindInDependentProjectsAsync(loaded, owner, id, symbol, cancellationToken).ConfigureAwait(false)
				: [];
		if (isAlwaysMissed)
		{
			requested.Add(owner.Id, symbol);
		}

		if (requested.Count == 0)
		{
			return [];
		}

		(string name, string? keyword) = symbol switch
		{
			IMethodSymbol { MethodKind: MethodKind.Constructor } => (symbol.ContainingType.Name, null),
			IMethodSymbol { MethodKind: MethodKind.Conversion or MethodKind.UserDefinedOperator } => (symbol.Name, "operator"),
			// The name in metadata is part of the names of the accessors.
			IPropertySymbol { IsIndexer: true } => (symbol.MetadataName, "this"),
			_ => (symbol.Name, (string?)null),
		};

		List<(Document Document, List<int> Positions)> matches = [];
		foreach (SearchedDocument source in await loaded.GetDocumentsAsync(cancellationToken).ConfigureAwait(false))
		{
			if (!requested.ContainsKey(source.Document.Project.Id))
			{
				continue;
			}

			List<int>? positions = null;
			source.Crefs ??= FindCrefs(await source.Document.GetTextAsync(cancellationToken).ConfigureAwait(false));
			foreach (WrittenCref cref in source.Crefs)
			{
				if (cref.Text is null
					|| cref.Text.Contains(name, StringComparison.Ordinal)
					|| (keyword is not null && cref.Text.Contains(keyword, StringComparison.Ordinal)))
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

		ConcurrentBag<AdditionalReference> found = [];
		await Parallel.ForEachAsync(matches, cancellationToken, async (match, token) =>
		{
			(Document document, List<int> positions) = match;
			ISymbol target = requested[document.Project.Id];
			SyntaxNode root = (await document.GetSyntaxRootAsync(token).ConfigureAwait(false))!;
			SemanticModel? model = null;
			foreach (int position in positions)
			{
				if (FindExactToken(root, position).Parent is not XmlCrefAttributeSyntax { Cref: CrefSyntax cref })
				{
					continue;
				}

				model ??= (await document.GetSemanticModelAsync(token).ConfigureAwait(false))!;
				foreach (SyntaxNode node in cref.DescendantNodesAndSelf())
				{
					// Roslyn's search uses the same position for an operator that it finds.
					int? start = node switch
					{
						ConversionOperatorMemberCrefSyntax conversion => conversion.ImplicitOrExplicitKeyword.SpanStart,
						IndexerMemberCrefSyntax indexer => indexer.ThisKeyword.SpanStart,
						OperatorMemberCrefSyntax @operator => @operator.OperatorToken.SpanStart,
						SimpleNameSyntax simpleName => simpleName.Identifier.SpanStart,
						_ => null,
					};
					if (start is not int nameStart)
					{
						continue;
					}

					SymbolInfo info = model.GetSymbolInfo(node, token);
					if (RefersTo(info, target))
					{
						found.Add(new AdditionalReference(
							document,
							nameStart,
							id,
							ReferenceUsage.Documentation,
							IsImplicit: false,
							IsUncertain: info.Symbol is null));
					}
				}
			}
		}).ConfigureAwait(false);

		return found;

		static bool RefersTo(SymbolInfo info, ISymbol target)
		{
			if (info.Symbol is ISymbol only)
			{
				return IsPartOf(only.OriginalDefinition, target);
			}

			foreach (ISymbol candidate in info.CandidateSymbols)
			{
				if (IsPartOf(candidate.OriginalDefinition, target))
				{
					return true;
				}
			}

			return false;
		}
	}

	/// <summary>
	/// Finds what a type or a member is to each of the other projects whose code can refer to it.
	/// </summary>
	/// <remarks>
	/// Roslyn can give a project symbols of its own for what another one declares, so what it refers to has to be compared with
	/// those.
	/// </remarks>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="owner">The project that declares the symbol.</param>
	/// <param name="id">The identity of the type or the member.</param>
	/// <param name="symbol">The type or the member, which isn't an extension block.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The symbols by project, without the project that declares the type or the member.</returns>
	private static async Task<Dictionary<ProjectId, ISymbol>> FindInDependentProjectsAsync(
		LoadedSolution loaded,
		Project owner,
		SymbolIdentity id,
		ISymbol symbol,
		CancellationToken cancellationToken)
	{
		INamedTypeSymbol type = symbol as INamedTypeSymbol ?? symbol.ContainingType;
		if (type.TypeKind == TypeKind.Extension)
		{
			type = type.ContainingType;
		}

		Dictionary<ProjectId, ISymbol> symbols = [];
		foreach ((IAssemblySymbol assembly, INamedTypeSymbol sameType) in
			await FindDependentAssembliesAsync(loaded, owner, type, cancellationToken).ConfigureAwait(false))
		{
			ProjectId project = loaded.Solution.GetProject(assembly, cancellationToken)!.Id;
			if (project != owner.Id && (symbol is INamedTypeSymbol ? sameType : FindSameMember(sameType)) is ISymbol same)
			{
				symbols.Add(project, same);
			}
		}

		return symbols;

		ISymbol? FindSameMember(INamedTypeSymbol type)
		{
			foreach (ISymbol member in GetWrittenMembers(type))
			{
				if (member.MetadataName == symbol.MetadataName && member.GetDocumentationCommentId() == id.DocumentationId)
				{
					return member;
				}
			}

			return null;
		}
	}

	/// <summary>
	/// Gets the accessibility of a symbol as far as it makes a difference for crefs in other projects.
	/// </summary>
	/// <remarks>
	/// The compiler also resolves a cref to something that the code around it can't access. Only what is private in another
	/// project is out of reach, unless it is a constructor.
	/// </remarks>
	/// <param name="symbol">The type or the member.</param>
	/// <returns>
	/// <see cref="Accessibility.Public"/> if code in other projects can access the symbol, if only in a derived class;
	/// <see cref="Accessibility.Internal"/> if it can't, but crefs can refer to the symbol; or
	/// <see cref="Accessibility.Private"/> if not even those can.
	/// </returns>
	private static Accessibility GetCrefAccessibility(ISymbol symbol)
	{
		Accessibility accessibility = Accessibility.Public;
		for (ISymbol? current = symbol; current is not null; current = current.ContainingType)
		{
			switch (current)
			{
				case INamedTypeSymbol { IsFileLocal: true }:
					return Accessibility.Private;
				case IMethodSymbol { MethodKind: MethodKind.Constructor, DeclaredAccessibility: Accessibility.Private }:
				case { DeclaredAccessibility: Accessibility.Internal or Accessibility.ProtectedAndInternal }:
					accessibility = Accessibility.Internal;
					break;
				case { DeclaredAccessibility: Accessibility.Private }:
					return Accessibility.Private;
			}
		}

		return accessibility;
	}
}
