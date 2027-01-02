using System.Text.Json.Serialization;

namespace SymNet.Analysis;

/// <summary>
/// Represents a type or a member whose documentation another one inherits.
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
/// has it in. Text outside every element is <c>text</c>.
/// </param>
/// <param name="IsExtensionBlock">
/// <see langword="true"/> if <see cref="DocumentationResult.ExtensionBlock"/> has the elements; otherwise,
/// <see langword="false"/>, which JSON leaves out.
/// </param>
public sealed record InheritedDocumentation(
	string Name,
	SymbolIdentity? Id,
	string? DocumentationId,
	IReadOnlyList<string> Elements,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsExtensionBlock);
