using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SymNet.Analysis;

public static partial class SolutionQueries
{
	/// <summary>
	/// Gets what the source says about a type or a member in its documentation comment.
	/// </summary>
	/// <remarks>
	/// Only the symbol's own comment is read, along with the files that it includes. If it says that it inherits documentation
	/// from another symbol, the result says so too, but doesn't have that documentation.
	/// </remarks>
	/// <param name="loaded">The solution that contains the symbol.</param>
	/// <param name="symbolId">The identity of the type or the member.</param>
	/// <param name="includeXml">
	/// <see langword="true"/> to also return the XML of the comment, or its source text if the compiler ignores it; otherwise,
	/// <see langword="false"/>.
	/// </param>
	/// <param name="cancellationToken">The token that cancels the query.</param>
	/// <returns>The documentation, which is also a result if there is none.</returns>
	/// <exception cref="AnalysisException">
	/// Thrown when <paramref name="symbolId"/> doesn't identify exactly one type or member.
	/// </exception>
	public static async Task<DocumentationResult> GetDocumentationAsync(
		LoadedSolution loaded,
		SymbolIdentity symbolId,
		bool includeXml,
		CancellationToken cancellationToken)
	{
		(_, ISymbol symbol) = await ResolveSymbolAsync(loaded, symbolId, cancellationToken).ConfigureAwait(false);
		INamedTypeSymbol type = symbol as INamedTypeSymbol ?? symbol.ContainingType;

		// Roslyn models an extension block as a nested type. It has a comment of its own, but no ID that a tool returns.
		INamedTypeSymbol? block = null;
		if (type.TypeKind == TypeKind.Extension)
		{
			block = type;
			type = type.ContainingType;
		}

		string typeId = type.GetDocumentationCommentId()!;
		List<string>? problems = null;
		(DocumentationSections? documentation, string? xml) = ReadDocumentation(
			symbol,
			typeId,
			includeXml,
			"The compiler ignores the documentation comment because its XML isn't well-formed. If this is a partial type or member, "
				+ "one malformed part is enough for that.",
			ref problems,
			cancellationToken);

		DocumentationSections? blockDocumentation = null;
		string? blockXml = null;
		if (block is not null)
		{
			(blockDocumentation, blockXml) = ReadDocumentation(
				block,
				typeId,
				includeXml,
				"The compiler ignores the documentation comment of the extension block around the member because its XML isn't "
					+ "well-formed.",
				ref problems,
				cancellationToken);
		}

		// The freshness comes last, because reading an included file for the first time can show that the solution is outdated.
		return new DocumentationResult(
			documentation,
			blockDocumentation,
			problems,
			xml,
			blockXml,
			loaded.Problems.Count,
			loaded.Freshness);
	}

	/// <summary>
	/// Gets the source text of the documentation comments in front of every declaration of a symbol.
	/// </summary>
	/// <param name="symbol">The symbol, whose comments don't have to be well-formed.</param>
	/// <param name="cancellationToken">The token that cancels the query.</param>
	/// <returns>The comments as they are in the source, with an empty line between them.</returns>
	private static string GetCommentSource(ISymbol symbol, CancellationToken cancellationToken)
	{
		List<string> comments = [];
		for (ISymbol? part = symbol; part is not null; part = GetPartialImplementation(part))
		{
			foreach (SyntaxReference reference in part.DeclaringSyntaxReferences)
			{
				// Fields that share a declaration share its comment.
				SyntaxNode node = reference.GetSyntax(cancellationToken);
				node = node is VariableDeclaratorSyntax ? node.FirstAncestorOrSelf<BaseFieldDeclarationSyntax>() ?? node : node;
				foreach (SyntaxTrivia trivia in node.GetLeadingTrivia())
				{
					if (trivia.GetStructure() is DocumentationCommentTriviaSyntax comment)
					{
						comments.Add(comment.ToFullString().ReplaceLineEndings("\n").TrimEnd());
					}
				}
			}
		}

		return string.Join("\n\n", comments);
	}

	/// <summary>
	/// Gets the constructor whose parameter declares a property of a record.
	/// </summary>
	/// <param name="symbol">The symbol.</param>
	/// <param name="cancellationToken">The token that cancels the query.</param>
	/// <returns>The constructor, or <see langword="null"/> if the symbol isn't such a property.</returns>
	private static IMethodSymbol? GetPositionalConstructor(ISymbol symbol, CancellationToken cancellationToken)
	{
		if (symbol is IPropertySymbol { DeclaringSyntaxReferences: [SyntaxReference property] }
			&& property.GetSyntax(cancellationToken) is ParameterSyntax { Parent.Parent: SyntaxNode declaration })
		{
			foreach (IMethodSymbol constructor in symbol.ContainingType.InstanceConstructors)
			{
				if (constructor.DeclaringSyntaxReferences is [SyntaxReference reference]
					&& reference.GetSyntax(cancellationToken) == declaration)
				{
					return constructor;
				}
			}
		}

		return null;
	}

	/// <summary>
	/// Determines whether the compiler removed an include from a comment without putting anything in its place.
	/// </summary>
	/// <remarks>
	/// It does that if the path of the include selects something other than elements. An XML comment is then all that is left. Every
	/// other include that fails has such a comment in front of it. The comments of the included files themselves are never in
	/// the XML.
	/// </remarks>
	/// <param name="symbol">The symbol.</param>
	/// <param name="xml">The XML of its comment, with the included files.</param>
	/// <param name="cancellationToken">The token that cancels the query.</param>
	/// <returns><see langword="true"/> if an include is missing; otherwise, <see langword="false"/>.</returns>
	private static bool IsIncludeMissing(ISymbol symbol, string xml, CancellationToken cancellationToken)
	{
		const string COMMENT = "<!--";

		int comments = xml.AsSpan().Count(COMMENT);
		if (comments == 0)
		{
			return false;
		}

		string original = symbol.GetDocumentationCommentXml(cancellationToken: cancellationToken)!;

		return comments - original.AsSpan().Count(COMMENT) > xml.AsSpan().Count("--><include");
	}

	/// <summary>
	/// Reads the documentation comment of a symbol.
	/// </summary>
	/// <param name="symbol">The symbol, which can be an extension block.</param>
	/// <param name="typeId">The documentation ID of the type that declares the symbol, or of the symbol itself if it is a type.</param>
	/// <param name="includeXml">Whether to also return the XML.</param>
	/// <param name="malformedProblem">The problem to add if the compiler ignores the comment.</param>
	/// <param name="problems">The list to add problems to, which is created for the first one.</param>
	/// <param name="cancellationToken">The token that cancels the query.</param>
	/// <returns>
	/// The content of the comment, if there is any that the compiler doesn't ignore, and the XML, if it is requested and there is a
	/// comment.
	/// </returns>
	private static (DocumentationSections? Documentation, string? Xml) ReadDocumentation(
		ISymbol symbol,
		string typeId,
		bool includeXml,
		string malformedProblem,
		ref List<string>? problems,
		CancellationToken cancellationToken)
	{
		string? xml = symbol.GetDocumentationCommentXml(expandIncludes: true, cancellationToken: cancellationToken);
		if (string.IsNullOrEmpty(xml))
		{
			// The comment of a record also describes the properties that its parameters declare. If the compiler ignores that comment,
			// it says so for the constructor, but returns nothing for the properties.
			if (GetPositionalConstructor(symbol, cancellationToken) is not IMethodSymbol constructor)
			{
				return default;
			}

			symbol = constructor;
			xml = constructor.GetDocumentationCommentXml(expandIncludes: true, cancellationToken: cancellationToken);
			if (string.IsNullOrEmpty(xml) || !DocumentationReader.IsIgnored(xml))
			{
				return default;
			}
		}

		if (!DocumentationReader.TryRead(xml, typeId, ref problems, out DocumentationSections? documentation))
		{
			problems ??= [];
			problems.Add(malformedProblem);

			return (null, includeXml ? GetCommentSource(symbol, cancellationToken) : null);
		}

		if (IsIncludeMissing(symbol, xml, cancellationToken))
		{
			problems ??= [];
			problems.Add("The documentation that an include refers to is missing, because its path selects something other than elements.");
		}

		// The compiler uses the line endings of the operating system for some of the lines, and those of the source for the others.
		return (documentation, includeXml ? xml.ReplaceLineEndings("\n").TrimEnd() : null);
	}
}
