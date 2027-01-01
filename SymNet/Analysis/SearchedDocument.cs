using Microsoft.CodeAnalysis;

namespace SymNet.Analysis;

/// <summary>
/// Represents a C# document of a loaded solution, along with what searches have found out about its text.
/// </summary>
/// <remarks>
/// Several threads can use an instance at once. The text never changes, so they can only find out the same thing.
/// </remarks>
internal sealed class SearchedDocument
{
	/// <summary>
	/// Gets or sets the places that look like a cref.
	/// </summary>
	/// <value>The places, in order, or <see langword="null"/> if no search has looked for them yet.</value>
	public WrittenCref[]? Crefs { get; set; }

	/// <summary>
	/// Gets the document.
	/// </summary>
	/// <value>The document.</value>
	public Document Document { get; }

	/// <summary>
	/// Gets or sets the places that can make the text of an identifier differ from its name.
	/// </summary>
	/// <value>The places, in order, or <see langword="null"/> if no search has looked for them yet.</value>
	public Respelling[]? Respellings { get; set; }

	/// <summary>
	/// Initializes a new <see cref="SearchedDocument"/> instance for a document that no search has looked at.
	/// </summary>
	/// <param name="document">The document.</param>
	public SearchedDocument(Document document)
	{
		this.Document = document;
	}
}

/// <summary>
/// Represents a place in source that can make the text of an identifier differ from its name.
/// </summary>
/// <param name="Position">The position in the text.</param>
/// <param name="Character">
/// The character of the name that the place stands for, or <see langword="null"/> if it can be in any name.
/// </param>
internal readonly record struct Respelling(int Position, char? Character);

/// <summary>
/// Represents a place in source that looks like a cref. Only the syntax shows whether it is one.
/// </summary>
/// <param name="Position">The position of the quote that its value starts with.</param>
/// <param name="Text">
/// The value as it is written, or <see langword="null"/> if it can contain a name that isn't in its text.
/// </param>
internal readonly record struct WrittenCref(int Position, string? Text);
