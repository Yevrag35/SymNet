namespace SymNet.Analysis;

/// <summary>
/// Represents what a type's or a member's own documentation comment says, including the files that it includes.
/// </summary>
/// <param name="Documentation">
/// The content of the comment, or <see langword="null"/> if there is no comment, it has no content, or the compiler ignores
/// it. <paramref name="Problems"/> says if it is the last of these.
/// </param>
/// <param name="ExtensionBlock">
/// The content of the comment on the extension block that declares the member, which describes the receiver and the type
/// parameters of the block. It is <see langword="null"/> if the member isn't in an extension block or the block has no such
/// content.
/// </param>
/// <param name="Problems">
/// The reasons that documentation is missing although it is in the source, such as malformed XML or a file that can't be
/// included, or <see langword="null"/> if there are none.
/// </param>
/// <param name="Xml">
/// The XML that the compiler created from the comment, or the source text of the comment if the compiler ignores it. It is
/// <see langword="null"/> if it wasn't requested or there is no comment.
/// </param>
/// <param name="ExtensionBlockXml">
/// The same as <paramref name="Xml"/>, but for the comment on the extension block that declares the member.
/// </param>
/// <param name="LoadProblemCount">
/// The number of problems detected while loading the solution. When it isn't zero, references in the text can be unresolved.
/// Zero doesn't mean that the solution compiles.
/// </param>
/// <param name="Freshness">
/// The reason that the result can be outdated, or <see langword="null"/> if no changed file was detected, which doesn't mean
/// that there is none.
/// </param>
public sealed record DocumentationResult(
	DocumentationSections? Documentation,
	DocumentationSections? ExtensionBlock,
	IReadOnlyList<string>? Problems,
	string? Xml,
	string? ExtensionBlockXml,
	int LoadProblemCount,
	Freshness? Freshness);
