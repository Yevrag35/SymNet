using Microsoft.CodeAnalysis;

namespace SymNet.Analysis;

/// <summary>
/// Represents a place where code in brackets uses a member, which Roslyn's search for references doesn't find.
/// </summary>
/// <param name="Document">The document that contains the brackets.</param>
/// <param name="Start">The position of the opening bracket in the text of the document.</param>
/// <param name="Member">The identity of the member, which the solution declares.</param>
/// <param name="Usage">What the code does with the member.</param>
/// <param name="IsImplicit">
/// <see langword="true"/> if the source doesn't name the member, such as the <c>Slice</c> method in <c>buffer[1..3]</c>;
/// <see langword="false"/> for an indexer, because the brackets are how code refers to one.
/// </param>
internal sealed record BracketReference(
	Document Document,
	int Start,
	SymbolIdentity Member,
	ReferenceUsage Usage,
	bool IsImplicit);
