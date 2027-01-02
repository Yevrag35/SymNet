namespace SymNet.Analysis;

/// <summary>
/// Represents the content of a documentation comment, as text that is divided by what it is about.
/// </summary>
/// <remarks>
/// <para>
/// The text is light Markdown. Code is in backticks or in a fenced block, each item of a list has a line of its own, and a
/// reference to a symbol is the symbol's short name, unless the author gave it a text of its own. Anything that the comment
/// doesn't have is <see langword="null"/>, which includes elements without any text.
/// </para>
/// <para>
/// The parts of a partial type can each have a comment. An element that appears in several of them is joined into one text,
/// with an empty line in between.
/// </para>
/// </remarks>
/// <param name="Summary">The description of the type or the member.</param>
/// <param name="Remarks">The details that the summary leaves out.</param>
/// <param name="TypeParameters">
/// The descriptions of type parameters by their names, in the order that they are written in.
/// </param>
/// <param name="Parameters">The descriptions of parameters by their names, in the order that they are written in.</param>
/// <param name="Returns">The description of what a method returns.</param>
/// <param name="Value">The description of what a property means.</param>
/// <param name="Exceptions">
/// The exceptions, in the order that they are written in. The same type appears once for each reason that the comment has an
/// element for.
/// </param>
/// <param name="Safety">What callers have to guarantee for memory safety.</param>
/// <param name="Example">The example of how to use the type or the member.</param>
/// <param name="SeeAlso">The names, addresses, or texts of what the comment refers to as related.</param>
/// <param name="Other">
/// The elements that have no field here, and text outside every element, in the order that they are written in. This is also where
/// each <c>inheritdoc</c> is that stands for a part of another comment, because it has a <c>path</c> or is inside another element.
/// </param>
public sealed record DocumentationSections(
	string? Summary,
	string? Remarks,
	IReadOnlyDictionary<string, string>? TypeParameters,
	IReadOnlyDictionary<string, string>? Parameters,
	string? Returns,
	string? Value,
	IReadOnlyList<ExceptionDocumentation>? Exceptions,
	string? Safety,
	string? Example,
	IReadOnlyList<string>? SeeAlso,
	IReadOnlyList<DocumentationElement>? Other);
