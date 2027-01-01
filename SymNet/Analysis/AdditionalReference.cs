using Microsoft.CodeAnalysis;

namespace SymNet.Analysis;

/// <summary>
/// Represents a reference to a type or a member that Roslyn's search for references doesn't find.
/// </summary>
/// <param name="Document">The document that contains the reference.</param>
/// <param name="Start">
/// The position of the reference in the text of the document: the opening bracket for a member that brackets use, the periods
/// for a slice in a list pattern, or the name or the documentation ID in a cref.
/// </param>
/// <param name="Symbol">The identity of the type or the member, which the solution declares.</param>
/// <param name="Usage">What the code does with the type or the member.</param>
/// <param name="IsImplicit">
/// <see langword="true"/> if the source doesn't name the member, such as the <c>Slice</c> method in <c>buffer[1..3]</c> or
/// anything that a list pattern uses; <see langword="false"/> for a name or an ID in a cref, and for an indexer that code refers
/// to with its brackets.
/// </param>
/// <param name="IsUncertain">
/// <see langword="true"/> if the reference might be to something else, such as an ambiguous cref; otherwise,
/// <see langword="false"/>.
/// </param>
internal sealed record AdditionalReference(
	Document Document,
	int Start,
	SymbolIdentity Symbol,
	ReferenceUsage Usage,
	bool IsImplicit,
	bool IsUncertain);
