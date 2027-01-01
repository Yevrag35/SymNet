using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace SymNet.Analysis;

public static partial class SolutionQueries
{
	/// <summary>
	/// Adds the members that the compiler chose for a list pattern, whether the code calls them or not.
	/// </summary>
	/// <param name="found">The collection to add to.</param>
	/// <param name="document">The document that contains the list pattern.</param>
	/// <param name="list">The list pattern.</param>
	private static void AddListPattern(ConcurrentBag<FoundBracket> found, Document document, IListPatternOperation list)
	{
		int start = list.Syntax.SpanStart;
		Add(list.LengthSymbol, start, ListPatternUses.ReadsLength(list));
		Add(list.IndexerSymbol, start, ListPatternUses.ReadsElement(list));
		foreach (IPatternOperation pattern in list.Patterns)
		{
			if (pattern is ISlicePatternOperation slice)
			{
				Add(slice.SliceSymbol, slice.Syntax.SpanStart, ListPatternUses.TakesSlice(list, slice));
			}
		}

		// The compiler doesn't choose a member for an array, or for a slice without a pattern.
		void Add(ISymbol? member, int position, bool isCalled)
		{
			if (member is not null)
			{
				ReferenceUsage usage = member is IMethodSymbol ? ReferenceUsage.Call : ReferenceUsage.Read;
				found.Add(new FoundBracket(
					document,
					position,
					member,
					isCalled ? usage : ReferenceUsage.PatternDependency,
					IsImplicit: true));
			}
		}
	}

	/// <summary>
	/// Finds the references to all members of the solution in brackets that Roslyn's search doesn't find.
	/// </summary>
	/// <remarks>
	/// <para>
	/// When code puts an <see cref="Index"/> or a <see cref="Range"/> in the brackets, and the type has no indexer for it, the
	/// compiler uses other members instead: an indexer that takes a number or a method named <c>Slice</c>, and a property named
	/// <c>Length</c> or <c>Count</c>. Roslyn's search only finds the indexer. List patterns use the same members, and it finds
	/// none of those.
	/// </para>
	/// <para>
	/// Roslyn's search also misses an indexer that isn't the last part of a null-conditional access, such as the one in
	/// <c>items?[0].Name</c>, and one that is used on its own result, such as the second one in <c>node["a"]["b"]</c>.
	/// </para>
	/// <para>
	/// Which members those are is always the compiler's own answer. The text only shows where there are brackets, which takes
	/// much less time than going through the syntax of every file. Most of them can be ruled out by the type of what is in them.
	/// </para>
	/// </remarks>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The references, in no particular order.</returns>
	private static async Task<ImmutableArray<AdditionalReference>> FindAllBracketReferencesAsync(
		LoadedSolution loaded,
		CancellationToken cancellationToken)
	{
		ConcurrentBag<FoundBracket> found = [];
		ImmutableArray<SearchedDocument> documents = await loaded.GetDocumentsAsync(cancellationToken).ConfigureAwait(false);
		await Parallel.ForEachAsync(documents, cancellationToken, async (source, token) =>
		{
			Document document = source.Document;
			string text = (await document.GetTextAsync(token).ConfigureAwait(false)).ToString();
			SyntaxNode? root = null;
			SemanticModel? model = null;
			for (int start = text.IndexOf('['); start >= 0; start = text.IndexOf('[', start + 1))
			{
				root ??= (await document.GetSyntaxRootAsync(token).ConfigureAwait(false))!;
				SyntaxToken bracket = root.FindToken(start);
				if (bracket.SpanStart != start || bracket.Parent is not (BracketedArgumentListSyntax or ListPatternSyntax))
				{
					continue;
				}

				BracketedArgumentListSyntax? arguments = bracket.Parent as BracketedArgumentListSyntax;
				bool isIndexerMissed = arguments is not null && IsIndexerMissed(arguments);
				if (arguments is not null && !isIndexerMissed && arguments.Arguments is not [{ Expression: not LiteralExpressionSyntax }])
				{
					continue;
				}

				model ??= GetModel((await document.Project.GetCompilationAsync(token).ConfigureAwait(false))!, root.SyntaxTree);
				if (arguments is null)
				{
					if (model.GetOperation(bracket.Parent, token) is IListPatternOperation list)
					{
						AddListPattern(found, document, list);
					}

					continue;
				}

				if (!isIndexerMissed && !IsIndexOrRange(model.GetTypeInfo(arguments.Arguments[0].Expression, token).Type))
				{
					continue;
				}

				IOperation? operation = model.GetOperation(arguments.Parent!, token);
				ISymbol? indexer = operation switch
				{
					IImplicitIndexerReferenceOperation implicitIndexer => implicitIndexer.IndexerSymbol,
					IPropertyReferenceOperation reference => reference.Property,
					_ => null,
				};
				if (indexer is IMethodSymbol)
				{
					found.Add(new FoundBracket(document, start, indexer, ReferenceUsage.Call, IsImplicit: true));
				}
				else if (indexer is not null && isIndexerMissed)
				{
					// The brackets are how code refers to an indexer, so this isn't implicit.
					found.Add(new FoundBracket(document, start, indexer, UsageClassifier.GetIndexerUsage(arguments), IsImplicit: false));
				}

				if (operation is IImplicitIndexerReferenceOperation pattern)
				{
					found.Add(new FoundBracket(
						document,
						start,
						pattern.LengthSymbol,
						ReadsLength(pattern.Argument) ? ReferenceUsage.Read : ReferenceUsage.PatternDependency,
						IsImplicit: true));
				}
			}
		}).ConfigureAwait(false);

		SymbolKeys keys = new(loaded, cancellationToken);
		ImmutableArray<AdditionalReference>.Builder references = ImmutableArray.CreateBuilder<AdditionalReference>();
		foreach (FoundBracket each in found)
		{
			// Most of these are members of .NET, such as the Slice method of a span.
			SymbolKey key = keys.Get(each.Member);
			if (key.Project is not null)
			{
				references.Add(new AdditionalReference(
					each.Document,
					each.Start,
					new SymbolIdentity(key.Project, key.DocumentationId, key.SourceFile),
					each.Usage,
					each.IsImplicit,
					IsUncertain: false));
			}
		}

		return references.ToImmutable();

		// The type of an expression is the same without the analysis of null values, which takes most of the time.
		static SemanticModel GetModel(Compilation compilation, SyntaxTree tree)
		{
#pragma warning disable RSEXPERIMENTAL001 // Roslyn can still change this option, which would be a compile error here.
			return compilation.GetSemanticModel(tree, SemanticModelOptions.DisableNullableAnalysis);
#pragma warning restore RSEXPERIMENTAL001
		}
	}

	/// <summary>
	/// Finds the references to a member in brackets that Roslyn's search doesn't find.
	/// </summary>
	/// <remarks>
	/// Only the first search for a member that brackets can use takes time. It looks at all brackets in the solution, and
	/// <paramref name="loaded"/> keeps what it finds.
	/// </remarks>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="id">The identity of the type or the member.</param>
	/// <param name="symbol">The type or the member.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The references, in no particular order.</returns>
	private static async Task<List<AdditionalReference>> FindBracketReferencesAsync(
		LoadedSolution loaded,
		SymbolIdentity id,
		ISymbol symbol,
		CancellationToken cancellationToken)
	{
		// The language fixes these names. The compiler decides everything else, such as which parameters a method needs.
		if (symbol is not (IMethodSymbol { Name: "Slice" }
			or IPropertySymbol { IsIndexer: true }
			or IPropertySymbol { Name: "Count" or "Length" }))
		{
			return [];
		}

		if (loaded.BracketReferences.IsDefault)
		{
			loaded.BracketReferences = await FindAllBracketReferencesAsync(loaded, cancellationToken).ConfigureAwait(false);
		}

		List<AdditionalReference> references = [];
		foreach (AdditionalReference reference in loaded.BracketReferences)
		{
			if (reference.Symbol == id)
			{
				references.Add(reference);
			}
		}

		return references;
	}

	/// <summary>
	/// Determines whether Roslyn's search can miss the indexer that brackets refer to.
	/// </summary>
	/// <param name="arguments">The brackets.</param>
	/// <returns>
	/// <see langword="true"/> if the brackets follow a question mark or other brackets; otherwise, <see langword="false"/>.
	/// </returns>
	private static bool IsIndexerMissed(BracketedArgumentListSyntax arguments)
	{
		if (arguments.Parent is not ElementAccessExpressionSyntax access)
		{
			return arguments.Parent is ElementBindingExpressionSyntax;
		}

		// Roslyn looks at what these are around, too.
		ExpressionSyntax receiver = access.Expression;
		while (receiver is ParenthesizedExpressionSyntax
			|| receiver.IsKind(SyntaxKind.SuppressNullableWarningExpression))
		{
			receiver = receiver is ParenthesizedExpressionSyntax parenthesized
				? parenthesized.Expression
				: ((PostfixUnaryExpressionSyntax)receiver).Operand;
		}

		return receiver is ElementAccessExpressionSyntax or ElementBindingExpressionSyntax;
	}

	/// <summary>
	/// Determines whether a type is <see cref="Index"/> or <see cref="Range"/>.
	/// </summary>
	/// <param name="type">The type of an expression, or <see langword="null"/> if it doesn't have one.</param>
	/// <returns><see langword="true"/> if it is; otherwise, <see langword="false"/>.</returns>
	private static bool IsIndexOrRange(ITypeSymbol? type)
	{
		return type is
		{
			Name: nameof(Index) or nameof(Range),
			ContainingSymbol: INamespaceSymbol { Name: nameof(System), ContainingNamespace.IsGlobalNamespace: true },
		};
	}

	/// <summary>
	/// Determines whether an index or a range makes the code read the length of what it is used with.
	/// </summary>
	/// <remarks>
	/// The compiler always needs a <c>Length</c> or <c>Count</c> property to exist. It only reads it if the length can make a
	/// difference, though. With two numbers that both count from the start, as in <c>buffer[1..3]</c>, it passes them on as they
	/// are.
	/// </remarks>
	/// <param name="argument">The index or the range in the brackets.</param>
	/// <returns><see langword="true"/> if the code reads the length; otherwise, <see langword="false"/>.</returns>
	private static bool ReadsLength(IOperation argument)
	{
		return argument is IRangeOperation range
			? range.RightOperand is null
				|| !IsNumberFromStart(range.RightOperand)
				|| (range.LeftOperand is not null && !IsNumberFromStart(range.LeftOperand))
			: !IsNumberFromStart(argument);

		static bool IsNumberFromStart(IOperation index)
		{
			return index is IConversionOperation { Operand.Type.SpecialType: SpecialType.System_Int32 }
				// The compiler does the same for new Index(1) and new Index(1, fromEnd: false).
				or IObjectCreationOperation
				{
					Arguments: [{ Value.ConstantValue.Value: >= 0 }, { Value.ConstantValue.Value: false }],
					Initializer: null,
				};
		}
	}

	/// <summary>
	/// Represents a reference in brackets to a member that might be declared outside the solution.
	/// </summary>
	/// <param name="Document">The document that contains the brackets.</param>
	/// <param name="Start">The position of the reference in the text of the document.</param>
	/// <param name="Member">The member.</param>
	/// <param name="Usage">What the code does with the member.</param>
	/// <param name="IsImplicit">
	/// <see langword="true"/> if the source doesn't name the member; otherwise, <see langword="false"/>.
	/// </param>
	private readonly record struct FoundBracket(
		Document Document,
		int Start,
		ISymbol Member,
		ReferenceUsage Usage,
		bool IsImplicit);
}
