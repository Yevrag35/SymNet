namespace SymNet.Analysis;

/// <summary>
/// Represents what the documentation comment of a type or a member says, including the files that it includes and the
/// documentation that it inherits.
/// </summary>
/// <param name="Documentation">
/// The content of the comment, or <see langword="null"/> if there is no comment, it has no content, or the compiler ignores
/// it. <paramref name="Problems"/> says if it is the last of these. A member without a comment that overrides or implements another
/// one has what it would inherit.
/// </param>
/// <param name="ExtensionBlock">
/// The content of the comment on the extension block that declares the member, which describes the receiver and the type
/// parameters of the block. It is <see langword="null"/> if the member isn't in an extension block or the block has no such
/// content.
/// </param>
/// <param name="References">
/// The types and members of the solution that the documentation refers to, in the order that it mentions them in, or
/// <see langword="null"/> if there are none. That includes what <paramref name="ConflictingDocumentation"/> refers to. Each is
/// listed once. Those of .NET and packages are left out, and so are members that the compiler adds, because no query accepts them.
/// </param>
/// <param name="UnresolvedReferences">
/// The references that the compiler can't resolve, which is usually a mistake in the documentation, or <see langword="null"/> if
/// there are none. They are as the author wrote them.
/// </param>
/// <param name="InheritedFrom">
/// The types and members that inherited parts of the documentation were written for, and those with parts that are left out because
/// something nearer has its own, or <see langword="null"/> if there is nothing to inherit.
/// </param>
/// <param name="ConflictingDocumentation">
/// What each of several interfaces, or members of them, says if they are equally near but disagree, or <see langword="null"/> if none
/// do. They are ordered by their names. Nothing of this is in <paramref name="Documentation"/>.
/// </param>
/// <param name="Problems">
/// The reasons that documentation is missing, such as malformed XML, a file that can't be included, or nothing to inherit from, or
/// <see langword="null"/> if there are none.
/// </param>
/// <param name="Xml">
/// The XML that the compiler created from the comment, before anything is inherited, or the source text of the comment if the
/// compiler ignores it. It is <see langword="null"/> if it wasn't requested or there is no comment.
/// </param>
/// <param name="ExtensionBlockXml">
/// The same as <paramref name="Xml"/>, but for the comment on the extension block that declares the member.
/// </param>
/// <param name="LoadProblemCount">
/// The number of problems detected while loading the solution. When it isn't zero, references can be unresolved although
/// they are correct. Zero doesn't mean that the solution compiles.
/// </param>
/// <param name="Freshness">
/// The reason that the result can be outdated, or <see langword="null"/> if no changed file was detected, which doesn't mean
/// that there is none.
/// </param>
public sealed record DocumentationResult(
	DocumentationSections? Documentation,
	DocumentationSections? ExtensionBlock,
	IReadOnlyList<DocumentationReference>? References,
	IReadOnlyList<string>? UnresolvedReferences,
	IReadOnlyList<InheritedDocumentation>? InheritedFrom,
	IReadOnlyList<ConflictingDocumentation>? ConflictingDocumentation,
	IReadOnlyList<string>? Problems,
	string? Xml,
	string? ExtensionBlockXml,
	int LoadProblemCount,
	Freshness? Freshness);
