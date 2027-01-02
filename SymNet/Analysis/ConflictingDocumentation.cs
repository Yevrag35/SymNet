using System.Text.Json.Serialization;

namespace SymNet.Analysis;

/// <summary>
/// Represents the documentation of one of several interfaces, or of a member of one, that disagree about what a type or a member
/// inherits.
/// </summary>
/// <remarks>
/// Nothing in the code says which of them is meant, so none of this is part of the documentation of the type or the member.
/// </remarks>
/// <param name="Name">
/// The name of the interface or its member, in the form that <see cref="DocumentationReference"/> has it in.
/// </param>
/// <param name="Id">
/// The identity of the interface or its member, or <see langword="null"/> if it isn't written in the source of the solution.
/// </param>
/// <param name="DocumentationId">
/// The documentation comment ID of the interface or its member, or <see langword="null"/> if <paramref name="Id"/> has it.
/// </param>
/// <param name="Documentation">
/// What it says, including what it inherits itself. Parameters have the names that they have in the type or the member that was asked
/// about.
/// </param>
/// <param name="IsExtensionBlock">
/// <see langword="true"/> if the extension block around the member would inherit it; otherwise, <see langword="false"/>, which JSON
/// leaves out.
/// </param>
/// <param name="IsImplicit">
/// <see langword="true"/> if the member has no comment, and would only inherit it because it overrides or implements another one;
/// otherwise, <see langword="false"/>, which JSON leaves out.
/// </param>
public sealed record ConflictingDocumentation(
	string Name,
	SymbolIdentity? Id,
	string? DocumentationId,
	DocumentationSections Documentation,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsExtensionBlock,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsImplicit);
