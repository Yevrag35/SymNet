namespace SymNet.Analysis;

/// <summary>
/// Represents a member that a type declares.
/// </summary>
/// <param name="Kind">The kind of member, such as <c>Method</c>, <c>Constructor</c>, or <c>Property</c>.</param>
/// <param name="Signature">The member's declaration, without its body.</param>
/// <param name="DocumentationId">
/// The member's documentation comment ID. It is only meaningful together with the identity of the containing type.
/// </param>
/// <param name="ExtensionBlock">
/// The extension block that declares the member, such as <c>Sample.TextExtensions.extension(string)</c>, or
/// <see langword="null"/> if the member isn't in one.
/// </param>
/// <param name="Locations">
/// The places that declare the member. A partial member that is implemented has two: its declaration, and then its
/// implementation.
/// </param>
public sealed record MemberSummary(
	string Kind,
	string Signature,
	string? DocumentationId,
	string? ExtensionBlock,
	IReadOnlyList<SourceLocation> Locations);
