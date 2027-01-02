namespace SymNet.Analysis;

/// <summary>
/// Represents the annotation of an element that nothing in its XML tells apart from others, which says where it was written.
/// </summary>
/// <remarks>
/// A copy of an element has an annotation that is equal to that of the original. So two elements with equal annotations are one
/// element that a comment inherited in two ways, and all others are different ones, even if they have the same text. Only
/// these elements have one: an include that the compiler couldn't replace, and an <c>exception</c> or a <c>seealso</c> without
/// anything that it refers to.
/// </remarks>
/// <param name="Comment">What identifies the comment that has the element, which is compared by its value.</param>
/// <param name="Name">The name of the element.</param>
/// <param name="Index">The number of such elements with the same name that the comment has in front of it.</param>
internal sealed record WrittenElement(object Comment, string Name, int Index)
{
	/// <summary>
	/// Gets where an include is, for a message that it failed.
	/// </summary>
	/// <value>
	/// The words that follow the word in, such as <c>'Library/Box.cs' (line 12)</c>, or <see langword="null"/> if the element isn't
	/// an include.
	/// </value>
	public string? Place { get; init; }
}
