using Microsoft.CodeAnalysis;

namespace SymNet.Analysis;

/// <summary>
/// Represents a place where code in brackets uses a member, which Roslyn's search for references doesn't find.
/// </summary>
/// <param name="Document">The document that contains the brackets.</param>
/// <param name="Start">
/// The position of the opening bracket in the text of the document, or that of the periods for a slice in a list pattern.
/// </param>
/// <param name="Member">The identity of the member, which the solution declares.</param>
/// <param name="Usage">What the code does with the member.</param>
/// <param name="IsImplicit">
/// <see langword="true"/> if the source doesn't name the member, such as the <c>Slice</c> method in <c>buffer[1..3]</c> or
/// anything that a list pattern uses; <see langword="false"/> for an indexer that code refers to with its brackets.
/// </param>
internal sealed record BracketReference(
	Document Document,
	int Start,
	SymbolIdentity Member,
	ReferenceUsage Usage,
	bool IsImplicit);
