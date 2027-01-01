namespace SymNet.Analysis;

/// <summary>
/// Represents a part of a documentation comment that has no field of its own in <see cref="DocumentationSections"/>.
/// </summary>
/// <param name="Element">
/// The name of the XML element, such as <c>inheritdoc</c> or a custom one, or <see langword="null"/> for text that isn't in
/// any element.
/// </param>
/// <param name="Attributes">
/// The attributes of the element by their names, in the order that they are written in, or <see langword="null"/> if it has
/// none. A <c>cref</c> is the name that <see cref="DocumentationResult.References"/> lists. If nothing is listed for it, it is
/// the documentation comment ID of what it refers to, the name that several candidates share, or the original text after
/// <c>!:</c> if it doesn't refer to anything.
/// </param>
/// <param name="Text">The text of the element, or <see langword="null"/> if it has none.</param>
public sealed record DocumentationElement(
	string? Element,
	IReadOnlyDictionary<string, string>? Attributes,
	string? Text);
