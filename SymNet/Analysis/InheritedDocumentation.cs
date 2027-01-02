using System.Text.Json.Serialization;

namespace SymNet.Analysis;

/// <summary>
/// Represents a type or a member whose documentation another one inherits, or would inherit if it didn't have its own.
/// </summary>
/// <param name="Name">
/// The name of the type or the member that the text was written for, in the form that <see cref="DocumentationReference"/> has it
/// in. One that only passed the text on isn't mentioned.
/// </param>
/// <param name="Id">
/// The identity of the type or the member, or <see langword="null"/> if it isn't written in the source of the solution.
/// </param>
/// <param name="DocumentationId">
/// The documentation comment ID of the type or the member, or <see langword="null"/> if <paramref name="Id"/> has it.
/// </param>
/// <param name="Elements">
/// The XML elements of the documentation that come from there, such as <c>summary</c>. Those that can appear several times also have
/// what they are about, such as <c>param index</c> or <c>exception System.ArgumentException</c>, in the form that the documentation
/// has it in. Text outside every element is <c>text</c>. An element is also listed if only some of its text comes from there. It is
/// <see langword="null"/> if none come from there.
/// </param>
/// <param name="OmittedElements">
/// The XML elements that this one has too, but that the documentation has from something nearer: the comment itself, or one that it
/// inherits from. They are in the same form as <paramref name="Elements"/>, without their text, which the documentation of this type
/// or member has. It is <see langword="null"/> if there are none.
/// </param>
/// <param name="IsExtensionBlock">
/// <see langword="true"/> if <see cref="DocumentationResult.ExtensionBlock"/> has the elements; otherwise,
/// <see langword="false"/>, which JSON leaves out.
/// </param>
/// <param name="IsImplicit">
/// <see langword="true"/> if the member has no comment, and only gets the documentation because it overrides or implements another
/// one; otherwise, <see langword="false"/>, which JSON leaves out.
/// </param>
public sealed record InheritedDocumentation(
	string Name,
	SymbolIdentity? Id,
	string? DocumentationId,
	IReadOnlyList<string>? Elements,
	IReadOnlyList<string>? OmittedElements,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsExtensionBlock,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsImplicit);
