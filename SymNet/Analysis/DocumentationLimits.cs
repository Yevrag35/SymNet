using System.Xml.Linq;

namespace SymNet.Analysis;

/// <summary>
/// Provides the limits for what documentation comments can become when they inherit from each other.
/// </summary>
/// <remarks>
/// <para>
/// A few short comments can stand for more text than fits into memory, because each one can use the next one several times. These
/// limits stop that, and nothing that an author writes on purpose should ever reach them. Each is about something different:
/// </para>
/// <list type="bullet">
/// <item>
/// <description>
/// <see cref="MAX_NESTING"/> and <see cref="MAX_INCLUDED_NESTING"/> are about elements inside each other, and protect the stack.
/// </description>
/// </item>
/// <item>
/// <description>
/// <see cref="MAX_COMMENT_SIZE"/> and <see cref="MAX_TYPE_NAME_LENGTH"/> are about the size of one result.
/// </description>
/// </item>
/// <item>
/// <description>
/// <see cref="EXPANSION_BUDGET"/> is about everything that is done for one comment, and the costs say how that is counted.
/// </description>
/// </item>
/// </list>
/// <para>
/// None of them is about how many comments inherit from each other in a row. That has no limit, and reading a comment for the first
/// time costs nothing.
/// </para>
/// <para>
/// The costs are in characters, and are about what the operations take compared with copying one. Whatever uses up the budget takes
/// about a second. It allocates less than 1 GB in that time, and never needs more than 450 MB at once, which includes a small
/// solution (.NET 11.0.1, 2027-01-02).
/// </para>
/// </remarks>
internal static class DocumentationLimits
{
	/// <summary>
	/// The cost of each element, attribute, and text, in addition to its characters.
	/// </summary>
	/// <remarks>
	/// It is about the memory that LINQ to XML needs for one. Without it, a comment with many empty elements would cost nothing.
	/// </remarks>
	public const int NODE_COST = 32;

	/// <summary>
	/// The cost of each entry of a list that one comment passes on to another, or that is compared with another entry.
	/// </summary>
	/// <remarks>
	/// The entries are the sides of a disagreement, the parts that are left out, and what an element was written for. An entry is
	/// only a reference to something that exists already. Most comments share the list of another one or find out that they have the
	/// same entries, which takes time but no memory. At worst, every entry is new and takes about 70 bytes. An answer that uses up the
	/// budget with them then allocates 0.6 GB, which isn't more than with other operations. With the cost of an element, four layers
	/// of 100 interfaces that disagree would already use it up, and that answer takes less than 0.1 seconds. A side that has to be
	/// copied, because a name in it changes, also costs what its elements do.
	/// </remarks>
	public const int ENTRY_COST = 4;

	/// <summary>
	/// The cost of evaluating a path, in addition to an eighth of the comment that it is evaluated for.
	/// </summary>
	/// <remarks>
	/// Most of it is for reading the expression, whatever it selects.
	/// </remarks>
	public const int PATH_COST = 256;

	/// <summary>
	/// The cost of reading a comment again, which only happens if it inherits from itself through others.
	/// </summary>
	public const int REPEATED_READ_COST = 256;

	/// <summary>
	/// The cost of everything that can be done to put one comment of an answer together.
	/// </summary>
	/// <remarks>
	/// Beyond it, the comment inherits nothing at all. Which part of it would be complete depends on the order in which the comments
	/// are read, but whether everything fits doesn't.
	/// </remarks>
	public const int EXPANSION_BUDGET = 33_554_432;

	/// <summary>
	/// The size of a comment with everything that it inherits, where each element, attribute, and text counts for
	/// <see cref="NODE_COST"/> more than its characters.
	/// </summary>
	/// <remarks>
	/// What would exceed it isn't inherited. This only depends on the comment and not on the question, so a comment is the same
	/// whoever inherits from it. Of 2.2 million comments in .NET and in packages, the largest has 19,460 characters and 170 elements.
	/// </remarks>
	public const int MAX_COMMENT_SIZE = 262_144;

	/// <summary>
	/// The number of elements that an include in an included file counts as.
	/// </summary>
	/// <remarks>
	/// The compiler needs about 1,080 bytes of the stack for each include that is inside of another one, and about 545 for each
	/// element (Roslyn 5.13.0, before the runtime optimizes its methods).
	/// </remarks>
	public const int INCLUDE_NESTING = 2;

	/// <summary>
	/// The number of elements that can be inside each other in an included file, with everything that it includes.
	/// </summary>
	/// <remarks>
	/// The compiler calls itself for each of them, and would end the process when the stack overflows. A stack of 1.5 MB has space for
	/// about 2,750 (Roslyn 5.13.0). A file that has more on its own counts as one that can't be read. An include that leads to more
	/// isn't replaced, and neither is one that stands for more than <see cref="MAX_COMMENT_SIZE"/>.
	/// </remarks>
	public const int MAX_INCLUDED_NESTING = 1000;

	/// <summary>
	/// The number of elements that can be inside each other before a comment doesn't inherit any more of them.
	/// </summary>
	/// <remarks>
	/// This isn't about how many comments inherit from each other, but about elements in elements, such as what the path
	/// <c>/summary</c> selects for the inside of a summary. Reading and copying them takes more of the stack with each one. A stack of
	/// 1.5 MB has space for over 1,000, or 2,000 in an optimized build (.NET 11.0.1).
	/// </remarks>
	public const int MAX_NESTING = 500;

	/// <summary>
	/// The number of characters in the name of a type argument before a text has a shorter form of it, such as
	/// <c>Dictionary&lt;...&gt;</c>.
	/// </summary>
	/// <remarks>
	/// If each interface derives from the next one with <c>Dictionary&lt;T, T&gt;</c>, the name doubles at each level.
	/// </remarks>
	public const int MAX_TYPE_NAME_LENGTH = 1000;

	/// <summary>
	/// Determines whether an element has more elements inside each other than allowed.
	/// </summary>
	/// <remarks>
	/// This doesn't call itself for each level, because it is what makes sure that there aren't too many of them.
	/// </remarks>
	/// <param name="element">The element.</param>
	/// <param name="outer">The number of elements that count in addition to those in <paramref name="element"/>.</param>
	/// <param name="limit">The number that is allowed.</param>
	/// <returns><see langword="true"/> if there are more; otherwise, <see langword="false"/>.</returns>
	public static bool IsNestedDeeper(XElement element, int outer, int limit)
	{
		if (!element.HasElements)
		{
			return false;
		}

		int depth = outer + 1;
		XNode node = element.FirstNode!;
		while (true)
		{
			if (node is XElement { HasElements: true } parent)
			{
				node = parent.FirstNode!;
				depth++;
				if (depth > limit)
				{
					return true;
				}

				continue;
			}

			while (node.NextNode is null)
			{
				node = node.Parent!;
				depth--;
				if (node == element)
				{
					return false;
				}
			}

			node = node.NextNode;
		}
	}
}
