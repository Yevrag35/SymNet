using System.Xml.Linq;
using SymNet.Buffers;

namespace SymNet.Analysis;

/// <summary>
/// Provides the rules by which one documentation comment inherits parts of another.
/// </summary>
/// <remarks>
/// <para>
/// It only knows the XML of comments. What their crefs refer to has to be known already, because that decides whether two comments
/// say the same. Which comment to inherit from is for the caller to find out.
/// </para>
/// <para>
/// A node that a comment inherits has the type or the member that it was written for as an annotation, which is a
/// <see cref="CrefTarget"/>. If several say the same, it has one for each. Nodes without one are the comment's own. Inherited nodes
/// are always copies, so a comment stays the same whoever inherits from it.
/// </para>
/// </remarks>
internal static class DocumentationInheritance
{
	/// <summary>
	/// The number of characters that fit on the stack, which is enough for most texts.
	/// </summary>
	private const int STACK_LENGTH = 256;

	/// <summary>
	/// Adds the sources of a comment to those of another one that says the same.
	/// </summary>
	/// <param name="comment">The comment to add them to, which consists of inherited nodes.</param>
	/// <param name="same">The other comment, which <see cref="AreEqual"/> is <see langword="true"/> for.</param>
	public static void AddSources(XElement comment, XElement same)
	{
		for (XNode? node = comment.FirstNode; node is not null; node = node.NextNode)
		{
			if (GetPart(node, NameChanges.None) is not Part part)
			{
				continue;
			}

			for (XNode? other = same.FirstNode; other is not null; other = other.NextNode)
			{
				if (GetPart(other, NameChanges.None) != part)
				{
					continue;
				}

				foreach (CrefTarget source in other.Annotations<CrefTarget>())
				{
					if (!HasSource(node, source))
					{
						node.AddAnnotation(source);
					}
				}
			}
		}
	}

	/// <summary>
	/// Determines whether two comments say the same.
	/// </summary>
	/// <remarks>
	/// Neither the order of their sections nor any whitespace that the text doesn't show makes a difference. Two crefs are only equal
	/// if they refer to the same type or member, whatever the text calls it.
	/// </remarks>
	/// <param name="first">The first comment.</param>
	/// <param name="second">The second comment.</param>
	/// <returns><see langword="true"/> if they do; otherwise, <see langword="false"/>.</returns>
	public static bool AreEqual(XElement first, XElement second)
	{
		List<XElement> remaining = [];
		foreach (XElement section in second.Elements())
		{
			if (!DocumentationReader.IsPartOfText(section.Name.LocalName))
			{
				remaining.Add(section);
			}
		}

		foreach (XElement section in first.Elements())
		{
			if (DocumentationReader.IsPartOfText(section.Name.LocalName))
			{
				continue;
			}

			int match = -1;
			for (int i = 0; i < remaining.Count && match < 0; i++)
			{
				match = AreElementsEqual(section, remaining[i]) ? i : -1;
			}

			if (match < 0)
			{
				return false;
			}

			remaining.RemoveAt(match);
		}

		return remaining.Count == 0 && AreTextsEqual(first, second, isComment: true);
	}

	/// <summary>
	/// Creates a copy of what one comment inherits from another.
	/// </summary>
	/// <param name="source">The comment to inherit from.</param>
	/// <param name="origin">
	/// The type or the member that <paramref name="source"/> belongs to, for the nodes in it that aren't inherited themselves, or
	/// <see langword="null"/> if the copy is for the same one.
	/// </param>
	/// <param name="names">The names to change in the copy.</param>
	/// <param name="inheriting">
	/// The comment that inherits, whose own parts are left out of the copy, or <see langword="null"/> to copy every part.
	/// </param>
	/// <returns>The parts to inherit, in their original order. It has no nodes if there are none.</returns>
	public static XElement Copy(XElement source, CrefTarget? origin, NameChanges names, XElement? inheriting)
	{
		HashSet<Part> own = inheriting is null ? [] : GetParts(inheriting);
		bool includesText = !own.Contains(Part.Text) && GetParts(source).Contains(Part.Text);
		XElement copy = new(source.Name);
		for (XNode? node = source.FirstNode; node is not null; node = node.NextNode)
		{
			XNode? copied = null;
			if (node is not XElement section || DocumentationReader.IsPartOfText(section.Name.LocalName))
			{
				copied = !includesText ? null
					: node is XText text ? new XText(text.Value)
					: node is XElement inline ? CopyElement(inline, names)
					: null;
			}
			else if (!IsEmpty(section) && names.IsKept(section) && (GetPart(section, names) is not Part part || !own.Contains(part)))
			{
				copied = CopyElement(section, names);
			}

			if (copied is null)
			{
				continue;
			}

			bool isInherited = false;
			foreach (CrefTarget known in node.Annotations<CrefTarget>())
			{
				copied.AddAnnotation(known);
				isInherited = true;
			}

			if (!isInherited && origin is not null)
			{
				copied.AddAnnotation(origin);
			}

			copy.Add(copied);
		}

		return copy;
	}

	/// <summary>
	/// Finds the elements that stand for the documentation of another type or member.
	/// </summary>
	/// <param name="comment">The comment.</param>
	/// <returns>
	/// The elements, or <see langword="null"/> if there are none. Those that only stand for a part of it, because they have a path or
	/// are inside another element, aren't included.
	/// </returns>
	public static List<XElement>? FindInheritdocs(XElement comment)
	{
		List<XElement>? inheritdocs = null;
		foreach (XElement element in comment.Elements())
		{
			if (element.Name.LocalName == "inheritdoc" && element.Attribute("path") is null)
			{
				(inheritdocs ??= []).Add(element);
			}
		}

		return inheritdocs;
	}

	/// <summary>
	/// Gets what a comment inherited, by where it is from.
	/// </summary>
	/// <param name="comment">The comment.</param>
	/// <returns>
	/// The names of the elements for each type or member that they were written for, in the order of the comment, or
	/// <see langword="null"/> if the comment inherited nothing.
	/// </returns>
	public static OrderedDictionary<CrefTarget, List<string>>? GetInherited(XElement comment)
	{
		OrderedDictionary<CrefTarget, List<string>>? inherited = null;
		for (XNode? node = comment.FirstNode; node is not null; node = node.NextNode)
		{
			string? name = null;
			foreach (CrefTarget source in node.Annotations<CrefTarget>())
			{
				name ??= GetName(node);
				if (name is null)
				{
					break;
				}

				inherited ??= [];
				if (!inherited.TryGetValue(source, out List<string>? names))
				{
					names = [];
					inherited.Add(source, names);
				}

				if (!names.Contains(name))
				{
					names.Add(name);
				}
			}
		}

		return inherited;
	}

	/// <summary>
	/// Determines whether a comment says anything.
	/// </summary>
	/// <param name="comment">The comment.</param>
	/// <returns>
	/// <see langword="false"/> if it only has elements without text, such as those that a template creates; otherwise,
	/// <see langword="true"/>.
	/// </returns>
	public static bool HasDocumentation(XElement comment)
	{
		for (XNode? node = comment.FirstNode; node is not null; node = node.NextNode)
		{
			if (node is XText text ? !string.IsNullOrWhiteSpace(text.Value) : node is XElement element && !IsEmpty(element))
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Moves everything in an element to another place, with the annotations.
	/// </summary>
	/// <param name="from">The element, which is empty afterwards.</param>
	/// <param name="before">The element to put the nodes in front of. It can be <paramref name="from"/> itself.</param>
	public static void MoveNodes(XElement from, XElement before)
	{
		while (from.FirstNode is XNode node)
		{
			// Adding a node that is still somewhere else would add a copy of it, without the annotations.
			node.Remove();
			before.AddBeforeSelf(node);
		}
	}

	/// <summary>
	/// Puts what a comment inherits in the place of the element that stands for it.
	/// </summary>
	/// <param name="inheritdoc">The element, which is removed from its comment.</param>
	/// <param name="inherited">
	/// What <see cref="Copy"/> returned, which is empty afterwards, or <see langword="null"/> if there is nothing to inherit.
	/// </param>
	public static void Replace(XElement inheritdoc, XElement? inherited)
	{
		if (inherited is not null)
		{
			MoveNodes(from: inherited, before: inheritdoc);
		}

		inheritdoc.Remove();
	}

	/// <summary>
	/// Adds the text that was collected so far to the parts of a content, if there is any.
	/// </summary>
	/// <param name="parts">The parts to add to.</param>
	/// <param name="text">The text, which is empty afterwards.</param>
	/// <param name="isAtBorder">Whether a space at the end of the text is never visible.</param>
	private static void AddText(List<object> parts, ref SpanStringBuilder text, bool isAtBorder)
	{
		if (isAtBorder && text.AsSpan() is [.., ' '])
		{
			text.Truncate(text.Length - 1);
		}

		if (text.Length > 0)
		{
			parts.Add(text.ToString());
			text.Clear();
		}
	}

	/// <summary>
	/// Determines whether the attributes of two elements mean the same.
	/// </summary>
	/// <param name="first">The first element.</param>
	/// <param name="second">The second element.</param>
	/// <returns><see langword="true"/> if they do; otherwise, <see langword="false"/>.</returns>
	private static bool AreAttributesEqual(XElement first, XElement second)
	{
		int count = 0;
		for (XAttribute? attribute = first.FirstAttribute; attribute is not null; attribute = attribute.NextAttribute)
		{
			if (second.Attribute(attribute.Name) is not XAttribute other || !GetMeaning(attribute).Equals(GetMeaning(other)))
			{
				return false;
			}

			count++;
		}

		for (XAttribute? attribute = second.FirstAttribute; attribute is not null; attribute = attribute.NextAttribute)
		{
			count--;
		}

		return count == 0;
	}

	/// <summary>
	/// Determines whether two elements say the same.
	/// </summary>
	/// <param name="first">The first element.</param>
	/// <param name="second">The second element.</param>
	/// <returns><see langword="true"/> if they do; otherwise, <see langword="false"/>.</returns>
	private static bool AreElementsEqual(XElement first, XElement second)
	{
		return first.Name == second.Name && AreAttributesEqual(first, second) && AreTextsEqual(first, second, isComment: false);
	}

	/// <summary>
	/// Determines whether the texts of two elements say the same.
	/// </summary>
	/// <param name="first">The first element.</param>
	/// <param name="second">The second element.</param>
	/// <param name="isComment">Whether they are whole comments, whose sections don't count.</param>
	/// <returns><see langword="true"/> if they do; otherwise, <see langword="false"/>.</returns>
	private static bool AreTextsEqual(XElement first, XElement second, bool isComment)
	{
		List<object> firstParts = GetTextParts(first, isComment);
		List<object> secondParts = GetTextParts(second, isComment);
		if (firstParts.Count != secondParts.Count)
		{
			return false;
		}

		for (int i = 0; i < firstParts.Count; i++)
		{
			if (firstParts[i] is XElement element
				? secondParts[i] is not XElement other || !AreElementsEqual(element, other)
				: !firstParts[i].Equals(secondParts[i]))
			{
				return false;
			}
		}

		return true;
	}

	/// <summary>
	/// Creates a copy of an element.
	/// </summary>
	/// <param name="element">The element.</param>
	/// <param name="names">The names to change in the copy.</param>
	/// <returns>The copy, whose attributes still have their annotations.</returns>
	private static XElement CopyElement(XElement element, NameChanges names)
	{
		if (names.GetTypeArgument(element) is string argument)
		{
			// Nothing that inherits from the copy has to change this name again, so it isn't that of a type parameter anymore.
			return new XElement("see", new XAttribute("langword", argument));
		}

		XElement copy = new(element.Name);
		for (XAttribute? attribute = element.FirstAttribute; attribute is not null; attribute = attribute.NextAttribute)
		{
			XAttribute copied = new(
				attribute.Name,
				attribute.Name.LocalName == "name" ? names.GetName(element.Name.LocalName, attribute.Value) : attribute.Value);
			foreach (object annotation in attribute.Annotations<object>())
			{
				copied.AddAnnotation(annotation);
			}

			copy.Add(copied);
		}

		if (!element.HasElements)
		{
			// Most elements only have text. Asking for their nodes would create one for it.
			copy.Add(element.Value);

			return copy;
		}

		for (XNode? node = element.FirstNode; node is not null; node = node.NextNode)
		{
			if (node is XText text)
			{
				copy.Add(new XText(text.Value));
			}
			else if (node is XElement child)
			{
				copy.Add(CopyElement(child, names));
			}
		}

		return copy;
	}

	/// <summary>
	/// Gets what an attribute has to have in common with another one to mean the same.
	/// </summary>
	/// <param name="attribute">The attribute.</param>
	/// <returns>What the cref refers to, or the value if the attribute isn't a cref or doesn't refer to a type or a member.</returns>
	private static object GetMeaning(XAttribute attribute)
	{
		return attribute.Annotation<CrefTarget>() ?? (object)attribute.Value;
	}

	/// <summary>
	/// Gets the name of a node in the form that results have it in.
	/// </summary>
	/// <param name="node">The node of a comment.</param>
	/// <returns>
	/// The name, or <see langword="null"/> if the result doesn't have anything of the node, such as whitespace between elements.
	/// </returns>
	private static string? GetName(XNode node)
	{
		if (node is XText text)
		{
			return string.IsNullOrWhiteSpace(text.Value) ? null : "text";
		}

		if (node is not XElement element)
		{
			return null;
		}

		string name = element.Name.LocalName;

		return name switch
		{
			_ when DocumentationReader.IsPartOfText(name) => "text",
			"include" => null,
			"param" or "typeparam" when element.Attribute("name")?.Value is string parameter => $"{name} {parameter}",
			"exception" when element.Attribute("cref") is XAttribute cref => $"{name} {DocumentationReader.GetExceptionType(cref)}",
			_ => name,
		};
	}

	/// <summary>
	/// Gets the part of a comment that a node belongs to.
	/// </summary>
	/// <param name="node">The node of a comment.</param>
	/// <param name="names">The names that the comment has after a change.</param>
	/// <returns>
	/// The part, or <see langword="null"/> if the node is none that another one could replace, such as an include.
	/// </returns>
	private static Part? GetPart(XNode node, NameChanges names)
	{
		if (node is not XElement element)
		{
			return node is XText text && !string.IsNullOrWhiteSpace(text.Value) ? Part.Text : null;
		}

		string name = element.Name.LocalName;
		switch (name)
		{
			case "include" or "inheritdoc":
				return null;

			case "param" or "typeparam":
				return new Part(name, element.Attribute("name")?.Value is string parameter ? names.GetName(name, parameter) : null);

			case "exception" or "seealso":
				return (element.Attribute("cref") ?? element.Attribute("href")) is XAttribute subject
					? new Part(name, GetMeaning(subject))
					: null;

			default:
				return DocumentationReader.IsPartOfText(name) ? Part.Text : new Part(name, Subject: null);
		}
	}

	/// <summary>
	/// Gets the parts that a comment has.
	/// </summary>
	/// <param name="comment">The comment.</param>
	/// <returns>The parts, without those that don't say anything.</returns>
	private static HashSet<Part> GetParts(XElement comment)
	{
		HashSet<Part> parts = [];
		for (XNode? node = comment.FirstNode; node is not null; node = node.NextNode)
		{
			if (GetPart(node, NameChanges.None) is Part part && !(node is XElement element && IsEmpty(element)))
			{
				_ = parts.Add(part);
			}
		}

		return parts;
	}

	/// <summary>
	/// Gets the text of an element, divided by the elements in it.
	/// </summary>
	/// <param name="parent">The element.</param>
	/// <param name="isComment">Whether it is a whole comment, whose sections are left out.</param>
	/// <returns>
	/// The elements, and strings for the text between them, without the whitespace that is never visible in a result.
	/// </returns>
	private static List<object> GetTextParts(XElement parent, bool isComment)
	{
		List<object> parts = [];
		SpanStringBuilder text = new(stackalloc char[STACK_LENGTH]);
		try
		{
			bool isAtBorder = true;
			for (XNode? node = parent.FirstNode; node is not null; node = node.NextNode)
			{
				if (node is XText characters)
				{
					DocumentationReader.AppendCollapsed(ref text, characters.Value, isAtBorder ? 0 : -1);
				}
				else if (node is XElement element)
				{
					string name = element.Name.LocalName;
					bool isSection = isComment && !DocumentationReader.IsPartOfText(name);
					isAtBorder = isSection
						|| name is "br" or "code" or "description" or "item" or "list" or "listheader" or "para" or "term";
					AddText(parts, ref text, isAtBorder);
					if (!isSection)
					{
						parts.Add(element);
					}
				}
			}

			AddText(parts, ref text, isAtBorder: true);

			return parts;
		}
		finally
		{
			text.Dispose();
		}
	}

	/// <summary>
	/// Determines whether a node is already known to come from a type or a member.
	/// </summary>
	/// <param name="node">The inherited node.</param>
	/// <param name="source">The type or the member.</param>
	/// <returns><see langword="true"/> if it is; otherwise, <see langword="false"/>.</returns>
	private static bool HasSource(XNode node, CrefTarget source)
	{
		foreach (CrefTarget known in node.Annotations<CrefTarget>())
		{
			if (known == source)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Determines whether a result leaves out an element because it has no text.
	/// </summary>
	/// <param name="element">The element of a comment.</param>
	/// <returns>
	/// <see langword="true"/> if it does; otherwise, <see langword="false"/>, which includes every element whose attributes say
	/// something on their own.
	/// </returns>
	private static bool IsEmpty(XElement element)
	{
		return element.Name.LocalName is "example" or "param" or "remarks" or "returns" or "safety" or "summary" or "typeparam" or "value"
			&& !DocumentationReader.HasContent(element);
	}

	/// <summary>
	/// Represents the names that are different for a type or a member that inherits than for the one that it inherits from.
	/// </summary>
	internal sealed class NameChanges
	{
		/// <summary>
		/// Gets the instance that changes nothing.
		/// </summary>
		/// <value>The instance.</value>
		public static NameChanges None { get; } = new();

		/// <summary>
		/// Gets the names of the parameters that the inheriting type or member has.
		/// </summary>
		/// <value>The names after the change, or <see langword="null"/> to keep the description of every parameter.</value>
		public IReadOnlyList<string>? KnownParameters { get; init; }

		/// <summary>
		/// Gets the names of the type parameters that the inheriting type or member has.
		/// </summary>
		/// <value>The names after the change, or <see langword="null"/> to keep the description of every type parameter.</value>
		public IReadOnlyList<string>? KnownTypeParameters { get; init; }

		/// <summary>
		/// Gets the new names of parameters.
		/// </summary>
		/// <value>The new names by the old ones, or <see langword="null"/> if all of them stay the same.</value>
		public Dictionary<string, string>? Parameters { get; init; }

		/// <summary>
		/// Gets what the type parameters of a type stand for.
		/// </summary>
		/// <value>
		/// The names of the type arguments by those of the type parameters, and whether each is a type parameter itself, or
		/// <see langword="null"/> if the type has no type arguments.
		/// </value>
		public Dictionary<string, (string Name, bool IsTypeParameter)>? TypeArguments { get; init; }

		/// <summary>
		/// Gets the new names of the type parameters of a method.
		/// </summary>
		/// <value>The new names by the old ones, or <see langword="null"/> if all of them stay the same.</value>
		public Dictionary<string, string>? TypeParameters { get; init; }

		/// <summary>
		/// Gets the name that a parameter or a type parameter has after the change.
		/// </summary>
		/// <param name="element">The name of the element that names it.</param>
		/// <param name="name">The name before the change.</param>
		/// <returns>The name, which is the same one if the element is about something else.</returns>
		public string GetName(string element, string name)
		{
			return element switch
			{
				"param" or "paramref" => this.Parameters?.GetValueOrDefault(name) ?? name,
				"typeparam" or "typeparamref" => this.TypeParameters?.GetValueOrDefault(name)
					?? this.TypeArguments?.GetValueOrDefault(name).Name
					?? name,
				_ => name,
			};
		}

		/// <summary>
		/// Gets the type that an element in a text stands for because its type parameter has a type argument.
		/// </summary>
		/// <param name="element">The element.</param>
		/// <returns>
		/// The name of the type argument, or <see langword="null"/> if the element isn't a reference to such a type parameter or has a
		/// text of its own.
		/// </returns>
		public string? GetTypeArgument(XElement element)
		{
			return this.TypeArguments is not null
				&& element.Name.LocalName == "typeparamref"
				&& element.Attribute("name")?.Value is string name
				&& !DocumentationReader.HasContent(element)
				? this.TypeArguments.GetValueOrDefault(name).Name
				: null;
		}

		/// <summary>
		/// Determines whether the inheriting type or member has what a section describes.
		/// </summary>
		/// <param name="section">The section of the comment to inherit from.</param>
		/// <returns>
		/// <see langword="false"/> if it describes a parameter or a type parameter that is missing there; otherwise,
		/// <see langword="true"/>.
		/// </returns>
		public bool IsKept(XElement section)
		{
			string element = section.Name.LocalName;
			if (element is not ("param" or "typeparam") || section.Attribute("name")?.Value is not string name)
			{
				return true;
			}

			if (element == "param")
			{
				return this.KnownParameters?.Contains(this.GetName(element, name)) ?? true;
			}

			if (this.TypeArguments is not null
				&& this.TypeArguments.TryGetValue(name, out (string Name, bool IsTypeParameter) argument)
				&& !argument.IsTypeParameter)
			{
				// Nobody can choose the type anymore, so there is nothing to describe.
				return false;
			}

			return this.KnownTypeParameters?.Contains(this.GetName(element, name)) ?? true;
		}
	}

	/// <summary>
	/// Represents a part of a comment that a comment only inherits if it doesn't have it itself.
	/// </summary>
	/// <param name="Element">The name of the element, or an empty string for text outside every element.</param>
	/// <param name="Subject">
	/// What tells it apart from other parts with the same element, such as the name of a parameter or the type of an exception, or
	/// <see langword="null"/> if all of them are one part.
	/// </param>
	private readonly record struct Part(string Element, object? Subject)
	{
		/// <summary>
		/// Gets the part that all text outside every element belongs to.
		/// </summary>
		/// <value>The part.</value>
		public static Part Text => new("", Subject: null);
	}
}
