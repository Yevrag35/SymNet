namespace SymNet.Analysis;

/// <summary>
/// Represents a member whose name matches a search.
/// </summary>
/// <param name="Id">The member's identity, which a search for references accepts.</param>
/// <param name="ContainingType">
/// The name of the type that declares the member, with its namespace, containing types, and type parameters. For an
/// extension member, it is the type around the extension block.
/// </param>
/// <param name="Kind">The kind of member, such as <c>Method</c>, <c>Constructor</c>, or <c>Property</c>.</param>
/// <param name="Signature">The member's declaration, without its body. Overloads differ in it.</param>
/// <param name="ExtensionBlock">
/// The extension block that declares the member, such as <c>Sample.TextExtensions.extension(string)</c>, or
/// <see langword="null"/> if the member isn't in one.
/// </param>
/// <param name="Locations">
/// The places that declare the member. A partial member that is implemented has two: its declaration, and then its
/// implementation.
/// </param>
public sealed record MemberMatch(
	SymbolIdentity Id,
	string ContainingType,
	string Kind,
	string Signature,
	string? ExtensionBlock,
	IReadOnlyList<SourceLocation> Locations);
