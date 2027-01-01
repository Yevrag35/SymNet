using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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
		(Project project, ISymbol symbol) = await ResolveSymbolAsync(loaded, symbolId, cancellationToken).ConfigureAwait(false);
		CSharpCompilation compilation = (CSharpCompilation)(await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
		INamedTypeSymbol type = symbol as INamedTypeSymbol ?? symbol.ContainingType;

		// Roslyn models an extension block as a nested type. It has a comment of its own, but no ID that a tool returns.
		INamedTypeSymbol? block = null;
		if (type.TypeKind == TypeKind.Extension)
		{
			block = type;
			type = type.ContainingType;
		}

		// The names in the text depend on everything that the whole answer refers to, so that comes before reading any of it.
		DocumentationComment comment = GetDocumentationComment(symbol, cancellationToken);
		DocumentationComment blockComment = block is null ? default : GetDocumentationComment(block, cancellationToken);
		CrefResolver crefs = new(loaded, compilation, type, cancellationToken);
		if (comment.Content is not null)
		{
			crefs.Add(symbol, comment.Content);
		}

		if (blockComment.Content is not null)
		{
			crefs.Add(block!, blockComment.Content);
		}

		crefs.ChooseNames();
		string typeId = type.GetDocumentationCommentId()!;
		List<string>? problems = null;
		DocumentationSections? documentation = ReadDocumentation(
			comment,
			typeId,
			"The compiler ignores the documentation comment because its XML isn't well-formed. If this is a partial type or member, "
				+ "one malformed part is enough for that.",
			ref problems,
			cancellationToken);
		DocumentationSections? blockDocumentation = ReadDocumentation(
			blockComment,
			typeId,
			"The compiler ignores the documentation comment of the extension block around the member because its XML isn't "
				+ "well-formed.",
			ref problems,
			cancellationToken);

		// The freshness comes last, because reading an included file for the first time can show that the solution is outdated.
		return new DocumentationResult(
			documentation,
			blockDocumentation,
			crefs.GetReferences(),
			crefs.Unresolved,
			problems,
			includeXml ? GetXml(comment, cancellationToken) : null,
			includeXml ? GetXml(blockComment, cancellationToken) : null,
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
				foreach (SyntaxTrivia trivia in GetDocumentedNode(reference, cancellationToken).GetLeadingTrivia())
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
	/// Gets the documentation comment of a symbol from the compiler.
	/// </summary>
	/// <param name="symbol">The symbol, which can be an extension block.</param>
	/// <param name="cancellationToken">The token that cancels the query.</param>
	/// <returns>The comment, or the <see langword="default"/> value if there is none.</returns>
	private static DocumentationComment GetDocumentationComment(ISymbol symbol, CancellationToken cancellationToken)
	{
		string? xml = symbol.GetDocumentationCommentXml(expandIncludes: true, cancellationToken: cancellationToken);
		if (!string.IsNullOrEmpty(xml))
		{
			return new DocumentationComment(symbol, xml, DocumentationReader.Parse(xml));
		}

		// The comment of a record also describes the properties that its parameters declare. If the compiler ignores that comment,
		// it says so for the constructor, but returns nothing for the properties.
		if (GetPositionalConstructor(symbol, cancellationToken) is IMethodSymbol constructor)
		{
			xml = constructor.GetDocumentationCommentXml(expandIncludes: true, cancellationToken: cancellationToken);
			if (!string.IsNullOrEmpty(xml) && DocumentationReader.IsIgnored(xml))
			{
				return new DocumentationComment(constructor, xml, Content: null);
			}
		}

		return default;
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
	/// Gets the XML of a comment in the form that results have it in.
	/// </summary>
	/// <param name="comment">The comment.</param>
	/// <param name="cancellationToken">The token that cancels the query.</param>
	/// <returns>
	/// The XML, the source text of the comment if the compiler ignores it, or <see langword="null"/> if there is no comment.
	/// </returns>
	private static string? GetXml(DocumentationComment comment, CancellationToken cancellationToken)
	{
		// The compiler uses the line endings of the operating system for some of the lines, and those of the source for the others.
		return comment.Xml is null ? null
			: comment.Content is null ? GetCommentSource(comment.Symbol, cancellationToken)
			: comment.Xml.ReplaceLineEndings("\n").TrimEnd();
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
	/// Reads a documentation comment.
	/// </summary>
	/// <param name="comment">The comment, whose crefs already have the names to use.</param>
	/// <param name="typeId">The documentation ID of the type that the comment belongs to.</param>
	/// <param name="malformedProblem">The problem to add if the compiler ignores the comment.</param>
	/// <param name="problems">The list to add problems to, which is created for the first one.</param>
	/// <param name="cancellationToken">The token that cancels the query.</param>
	/// <returns>The content of the comment, if there is any that the compiler doesn't ignore.</returns>
	private static DocumentationSections? ReadDocumentation(
		DocumentationComment comment,
		string typeId,
		string malformedProblem,
		ref List<string>? problems,
		CancellationToken cancellationToken)
	{
		if (comment.Xml is null)
		{
			return null;
		}

		if (comment.Content is null)
		{
			problems ??= [];
			problems.Add(malformedProblem);

			return null;
		}

		DocumentationSections? documentation = DocumentationReader.Read(comment.Content, typeId, ref problems);
		if (IsIncludeMissing(comment.Symbol, comment.Xml, cancellationToken))
		{
			problems ??= [];
			problems.Add("The documentation that an include refers to is missing, because its path selects something other than elements.");
		}

		return documentation;
	}

	/// <summary>
	/// Represents what the compiler created from a documentation comment.
	/// </summary>
	/// <param name="Symbol">
	/// The symbol that the comment is in front of. For a property that a parameter of a record declares, this is the constructor if
	/// the compiler ignores the comment.
	/// </param>
	/// <param name="Xml">The XML, or <see langword="null"/> if there is no comment.</param>
	/// <param name="Content">
	/// The elements of the XML, or <see langword="null"/> if there is no comment or the compiler ignores it.
	/// </param>
	private readonly record struct DocumentationComment(ISymbol Symbol, string? Xml, XElement? Content);
}
