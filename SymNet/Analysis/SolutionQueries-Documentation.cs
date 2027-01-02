using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SymNet.Analysis;

public static partial class SolutionQueries
{
	/// <summary>
	/// The problem that <see cref="IsIncludeMissing"/> finds.
	/// </summary>
	private const string MISSING_INCLUDE =
		"The documentation that an include refers to is missing, because its path selects something other than elements.";

	/// <summary>
	/// Gets what the documentation comment of a type or a member says, and what it inherits.
	/// </summary>
	/// <remarks>
	/// <para>
	/// What a comment says itself always stays, and an <c>inheritdoc</c> element adds to it. The result says which type or member each
	/// inherited element was written for, and which elements of it are left out because the comment already has them. If interfaces
	/// that are equally near disagree, nothing is inherited from any of them, and the result has what each one says instead.
	/// </para>
	/// <para>
	/// A member without a comment gets what such an element would give it if it overrides or implements another one. The result marks
	/// that, because nobody wrote that it holds for this member.
	/// </para>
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

		DocumentationComment comment = GetDocumentationComment(symbol, cancellationToken);
		DocumentationComment blockComment = block is null ? default : GetDocumentationComment(block, cancellationToken);

		// Most members without a comment have nothing to inherit from, and finding that out first is cheaper than the rest.
		bool isImplicit = InheritsImplicitly(symbol, comment) && InheritanceResolver.HasSource(symbol, cancellationToken);
		if (isImplicit)
		{
			comment = comment with { Content = DocumentationInheritance.CreateInheriting() };
		}

		SymbolKeys keys = new(loaded, cancellationToken);
		CrefResolver crefs = new(keys, compilation, type, cancellationToken);
		if (comment.Content is not null)
		{
			crefs.Resolve(compilation, symbol, comment.Content);
		}

		if (blockComment.Content is not null)
		{
			crefs.Resolve(compilation, block!, blockComment.Content);
		}

		InheritableComment? inheriting = null;
		InheritableComment? blockInheriting = null;
		if (HasInheritdoc(comment) || HasInheritdoc(blockComment))
		{
			InheritanceResolver inheritance = new(
				loaded.Solution,
				await GetReferencedCompilationsAsync(loaded.Solution, project, cancellationToken).ConfigureAwait(false),
				keys,
				crefs,
				cancellationToken);
			inheriting = comment.Content is null ? null
				: inheritance.Expand(symbol, compilation, comment.Content, isImplicit);
			blockInheriting = blockComment.Content is null ? null
				: inheritance.Expand(block!, compilation, blockComment.Content, isImplicit: false);
		}

		// The names in the text depend on everything that the whole answer refers to, so that comes before reading any of it.
		AddNamed(crefs, comment, inheriting);
		AddNamed(crefs, blockComment, blockInheriting);
		AddSources(crefs, inheriting);
		AddSources(crefs, blockInheriting);
		crefs.ChooseNames();
		string typeId = type.GetDocumentationCommentId()!;
		List<string>? problems = null;
		DocumentationSections? documentation = ReadDocumentation(
			comment,
			inheriting,
			typeId,
			"The compiler ignores the documentation comment because its XML isn't well-formed. If this is a partial type or member, "
				+ "one malformed part is enough for that.",
			ref problems,
			cancellationToken);
		DocumentationSections? blockDocumentation = ReadDocumentation(
			blockComment,
			blockInheriting,
			typeId,
			"The compiler ignores the documentation comment of the extension block around the member because its XML isn't "
				+ "well-formed.",
			ref problems,
			cancellationToken);
		List<InheritedDocumentation>? inherited = null;
		AddInherited(ref inherited, inheriting, isExtensionBlock: false);
		AddInherited(ref inherited, blockInheriting, isExtensionBlock: true);
		List<ConflictingDocumentation>? conflicts = null;
		AddConflicts(ref conflicts, inheriting, typeId, isExtensionBlock: false, ref problems);
		AddConflicts(ref conflicts, blockInheriting, typeId, isExtensionBlock: true, ref problems);

		// The freshness comes last, because reading an included file for the first time can show that the solution is outdated.
		return new DocumentationResult(
			documentation,
			blockDocumentation,
			crefs.GetReferences(),
			crefs.Unresolved,
			inherited,
			conflicts,
			problems,
			includeXml ? GetXml(comment, cancellationToken) : null,
			includeXml ? GetXml(blockComment, cancellationToken) : null,
			loaded.Problems.Count,
			loaded.Freshness);
	}

	/// <summary>
	/// Adds the documentation that interfaces disagree about to that of an answer.
	/// </summary>
	/// <param name="conflicts">The list to add to, which is created for the first one.</param>
	/// <param name="comment">The comment that would inherit it, or <see langword="null"/> if it inherits nothing.</param>
	/// <param name="typeId">The documentation ID of the type that the answer is about.</param>
	/// <param name="isExtensionBlock">Whether the comment is that of an extension block.</param>
	/// <param name="problems">The list to add problems to, which is created for the first one.</param>
	private static void AddConflicts(
		ref List<ConflictingDocumentation>? conflicts,
		InheritableComment? comment,
		string typeId,
		bool isExtensionBlock,
		ref List<string>? problems)
	{
		if (comment?.Conflicts is null)
		{
			return;
		}

		// The names are final now. Sorting keeps the order of those that only differ in their type arguments.
		foreach ((CrefTarget source, XElement content) in comment.Conflicts
			.OrderBy(static conflict => conflict.Source.Name, StringComparer.Ordinal)
			.ThenBy(static conflict => conflict.Source.DocumentationId, StringComparer.Ordinal)
			.ThenBy(static conflict => conflict.Source.Id?.Project.ToString(), StringComparer.Ordinal)
			.ThenBy(static conflict => conflict.Source.Id?.SourceFile, StringComparer.Ordinal))
		{
			if (DocumentationReader.Read(content, typeId, ref problems) is DocumentationSections documentation)
			{
				(conflicts ??= []).Add(new ConflictingDocumentation(
					source.Name,
					source.Id,
					source.Id is null ? source.DocumentationId : null,
					documentation,
					isExtensionBlock,
					comment.IsImplicit));
			}
		}
	}

	/// <summary>
	/// Adds where the inherited parts of a comment come from to an answer, and what else those sources have.
	/// </summary>
	/// <param name="inherited">The list to add to, which is created for the first one.</param>
	/// <param name="comment">
	/// The comment, whose sources already have the names to use, or <see langword="null"/> if it inherits nothing.
	/// </param>
	/// <param name="isExtensionBlock">Whether the comment is that of an extension block.</param>
	private static void AddInherited(
		ref List<InheritedDocumentation>? inherited,
		InheritableComment? comment,
		bool isExtensionBlock)
	{
		if (comment?.Content is null)
		{
			return;
		}

		foreach ((CrefTarget source, (List<string> elements, List<string> omitted)) in
			DocumentationInheritance.GetInherited(comment.Content, comment.Omitted?.Parts) ?? [])
		{
			(inherited ??= []).Add(new InheritedDocumentation(
				source.Name,
				source.Id,
				source.Id is null ? source.DocumentationId : null,
				elements.Count > 0 ? elements : null,
				omitted.Count > 0 ? omitted : null,
				isExtensionBlock,
				comment.IsImplicit));
		}
	}

	/// <summary>
	/// Adds everything that a comment of an answer refers to.
	/// </summary>
	/// <param name="crefs">What to add it to.</param>
	/// <param name="comment">The comment, with what it inherits.</param>
	/// <param name="inheriting">What else is known about what it inherits, if it inherits anything.</param>
	private static void AddNamed(CrefResolver crefs, DocumentationComment comment, InheritableComment? inheriting)
	{
		if (comment.Content is not null)
		{
			crefs.AddMentioned(comment.Content);
		}

		foreach ((_, XElement content) in inheriting?.Conflicts ?? [])
		{
			crefs.AddMentioned(content);
		}
	}

	/// <summary>
	/// Adds the types and members that the documentation of a comment comes from, or would if the comment didn't have its own.
	/// </summary>
	/// <param name="crefs">What to add them to.</param>
	/// <param name="comment">The comment, or <see langword="null"/> if it inherits nothing.</param>
	private static void AddSources(CrefResolver crefs, InheritableComment? comment)
	{
		if (comment?.Content is null)
		{
			return;
		}

		foreach (XNode node in comment.Content.Nodes())
		{
			foreach ((CrefTarget source, _) in DocumentationInheritance.GetSources(node))
			{
				crefs.AddSource(source);
			}
		}

		foreach ((CrefTarget source, _) in comment.Omitted?.Parts ?? [])
		{
			crefs.AddSource(source);
		}

		foreach ((CrefTarget source, _) in comment.Conflicts ?? [])
		{
			crefs.AddSource(source);
		}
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
	/// Determines whether a comment inherits documentation.
	/// </summary>
	/// <param name="comment">The comment.</param>
	/// <returns><see langword="true"/> if it has an element that says so; otherwise, <see langword="false"/>.</returns>
	private static bool HasInheritdoc(DocumentationComment comment)
	{
		return comment.Content is not null && DocumentationInheritance.FindInheritdocs(comment.Content) is not null;
	}

	/// <summary>
	/// Determines whether a member gets the documentation of what it overrides or implements although it doesn't say so.
	/// </summary>
	/// <param name="symbol">The type or the member. Nothing but a member that could have such a relation inherits like this.</param>
	/// <param name="comment">Its comment.</param>
	/// <returns>
	/// <see langword="true"/> if there is no comment, or only one without text; otherwise, <see langword="false"/>, also if the
	/// compiler ignores the comment.
	/// </returns>
	private static bool InheritsImplicitly(ISymbol symbol, DocumentationComment comment)
	{
		return symbol is IMethodSymbol { MethodKind: not MethodKind.Constructor } or IPropertySymbol or IEventSymbol
			&& (comment.Content is null ? comment.Xml is null : !DocumentationInheritance.HasDocumentation(comment.Content));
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
	/// <param name="inheriting">
	/// What is known about what the comment inherits, or <see langword="null"/> if it inherits nothing.
	/// </param>
	/// <param name="typeId">The documentation ID of the type that the comment belongs to.</param>
	/// <param name="malformedProblem">The problem to add if the compiler ignores the comment.</param>
	/// <param name="problems">The list to add problems to, which is created for the first one.</param>
	/// <param name="cancellationToken">The token that cancels the query.</param>
	/// <returns>The content of the comment, if there is any that the compiler doesn't ignore.</returns>
	private static DocumentationSections? ReadDocumentation(
		DocumentationComment comment,
		InheritableComment? inheriting,
		string typeId,
		string malformedProblem,
		ref List<string>? problems,
		CancellationToken cancellationToken)
	{
		if (comment.Content is null)
		{
			if (comment.Xml is not null)
			{
				problems ??= [];
				problems.Add(malformedProblem);
			}

			return null;
		}

		DocumentationSections? documentation = DocumentationReader.Read(comment.Content, typeId, ref problems);
		if (comment.Xml is not null && IsIncludeMissing(comment.Symbol, comment.Xml, cancellationToken))
		{
			problems ??= [];
			problems.Add(MISSING_INCLUDE);
		}

		if (inheriting?.GetProblems() is List<string> inherited)
		{
			problems ??= [];
			problems.AddRange(inherited);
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
	/// The elements of the XML, or <see langword="null"/> if there is no comment or the compiler ignores it. Unlike
	/// <paramref name="Xml"/>, they change when inherited documentation is added, which can also be all that there is.
	/// </param>
	private readonly record struct DocumentationComment(ISymbol Symbol, string? Xml, XElement? Content);
}
