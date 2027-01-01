using Microsoft.CodeAnalysis;

namespace SymNet.Analysis;

public static partial class SolutionQueries
{
	/// <summary>
	/// Gets what the source says about a type or a member in its documentation comment.
	/// </summary>
	/// <remarks>
	/// Only the symbol's own comment is read. If it says that it inherits or includes documentation from another place, the
	/// result says so too, but doesn't have that documentation.
	/// </remarks>
	/// <param name="loaded">The solution that contains the symbol.</param>
	/// <param name="symbolId">The identity of the type or the member.</param>
	/// <param name="cancellationToken">The token that cancels the query.</param>
	/// <returns>The documentation, which is also a result if there is none.</returns>
	/// <exception cref="AnalysisException">
	/// Thrown when <paramref name="symbolId"/> doesn't identify exactly one type or member.
	/// </exception>
	public static async Task<DocumentationResult> GetDocumentationAsync(
		LoadedSolution loaded,
		SymbolIdentity symbolId,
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
		if (!DocumentationReader.TryRead(
			symbol.GetDocumentationCommentXml(cancellationToken: cancellationToken),
			typeId,
			out DocumentationSections? documentation))
		{
			problems = [
				"The compiler ignores the documentation comment because its XML isn't well-formed. If this is a partial type or "
					+ "member, one malformed part is enough for that.",
			];
		}

		DocumentationSections? blockDocumentation = null;
		if (block is not null && !DocumentationReader.TryRead(
			block.GetDocumentationCommentXml(cancellationToken: cancellationToken),
			typeId,
			out blockDocumentation))
		{
			problems ??= [];
			problems.Add(
				"The compiler ignores the documentation comment of the extension block around the member because its XML isn't "
					+ "well-formed.");
		}

		return new DocumentationResult(
			documentation,
			blockDocumentation,
			problems,
			loaded.Problems.Count,
			loaded.Freshness);
	}
}
