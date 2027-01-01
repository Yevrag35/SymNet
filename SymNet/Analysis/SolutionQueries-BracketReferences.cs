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
	/// Finds the references to all members of the solution in brackets that Roslyn's search doesn't find.
	/// </summary>
	/// <remarks>
	/// <para>
	/// When code puts an <see cref="Index"/> or a <see cref="Range"/> in the brackets, and the type has no indexer for it, the
	/// compiler uses other members instead: an indexer that takes a number or a method named <c>Slice</c>, and a property named
	/// <c>Length</c> or <c>Count</c>. Roslyn's search only finds the indexer. It also misses every indexer that isn't the last
	/// part of a null-conditional access, such as the one in <c>items?[0].Name</c>.
	/// </para>
	/// <para>
	/// Which members those are is always the compiler's own answer. The text only shows where there are brackets, which takes
	/// much less time than going through the syntax of every file. Most of them can be ruled out by the type of what is in them.
	/// </para>
	/// </remarks>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The references, in no particular order.</returns>
	private static async Task<ImmutableArray<BracketReference>> FindAllBracketReferencesAsync(
		LoadedSolution loaded,
		CancellationToken cancellationToken)
	{
		ConcurrentBag<(Document Document, int Start, ISymbol Member, ReferenceUsage Usage)> found = [];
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
				if (bracket.SpanStart != start || bracket.Parent is not BracketedArgumentListSyntax brackets)
				{
					continue;
				}

				bool isConditional = brackets.Parent is ElementBindingExpressionSyntax;
				if (!isConditional && brackets.Arguments is not [{ Expression: not LiteralExpressionSyntax }])
				{
					continue;
				}

				model ??= GetModel((await document.Project.GetCompilationAsync(token).ConfigureAwait(false))!, root.SyntaxTree);
				if (!isConditional && !IsIndexOrRange(model.GetTypeInfo(brackets.Arguments[0].Expression, token).Type))
				{
					continue;
				}

				IOperation? operation = model.GetOperation(brackets.Parent!, token);
				ISymbol? indexer = operation switch
				{
					IImplicitIndexerReferenceOperation implicitIndexer => implicitIndexer.IndexerSymbol,
					IPropertyReferenceOperation reference => reference.Property,
					_ => null,
				};
				if (indexer is IMethodSymbol)
				{
					found.Add((document, start, indexer, ReferenceUsage.Call));
				}
				else if (indexer is not null && isConditional)
				{
					found.Add((document, start, indexer, GetIndexerUsage(brackets.Parent!)));
				}

				if (operation is IImplicitIndexerReferenceOperation pattern && ReadsLength(pattern.Argument))
				{
					found.Add((document, start, pattern.LengthSymbol, ReferenceUsage.Read));
				}
			}
		}).ConfigureAwait(false);

		MemberKeys keys = new(loaded, cancellationToken);
		ImmutableArray<BracketReference>.Builder references = ImmutableArray.CreateBuilder<BracketReference>();
		foreach ((Document document, int start, ISymbol member, ReferenceUsage usage) in found)
		{
			// Most of these are members of .NET, such as the Slice method of a span.
			MemberKey key = keys.Get(member);
			if (key.Project is not null)
			{
				references.Add(new BracketReference(
					document,
					start,
					new SymbolIdentity(key.Project, key.DocumentationId, key.SourceFile),
					usage,
					IsImplicit: member is not IPropertySymbol { IsIndexer: true }));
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
	private static async Task<List<BracketReference>> FindBracketReferencesAsync(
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

		List<BracketReference> references = [];
		foreach (BracketReference reference in loaded.BracketReferences)
		{
			if (reference.Member == id)
			{
				references.Add(reference);
			}
		}

		return references;
	}

	/// <summary>
	/// Gets what code does with an indexer in a null-conditional access.
	/// </summary>
	/// <param name="binding">The brackets, without what is in front of the question mark.</param>
	/// <returns>The usage.</returns>
	private static ReferenceUsage GetIndexerUsage(SyntaxNode binding)
	{
		// C# doesn't allow anything else here that changes the element, such as ++ or the ref keyword.
		if (binding.Parent is not AssignmentExpressionSyntax assignment || assignment.Left != binding)
		{
			return ReferenceUsage.Read;
		}

		return assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) ? ReferenceUsage.Write : ReferenceUsage.ReadWrite;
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
}
