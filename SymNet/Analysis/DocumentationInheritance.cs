using System.Xml.Linq;
using System.Xml.XPath;
using Microsoft.CodeAnalysis;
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
/// A node that a comment inherits has a <see cref="SourceList"/> as an annotation, which says what type or member it was written
/// for. If several say the same, it has all of them. Nodes without one are the comment's own. Inherited nodes are always copies, so
/// a comment stays the same whoever inherits from it.
/// </para>
/// <para>
/// If only something inside an element is inherited, the element directly below the comment has the annotation for all of it, and
/// an <see cref="OwnContent"/> if the comment wrote the rest. What a path selects from such an element therefore counts as coming
/// from everything that the element comes from.
/// </para>
/// </remarks>
internal static class DocumentationInheritance
{
	/// <summary>
	/// The number of elements that can be inside each other before a comment doesn't inherit any more of them.
	/// </summary>
	/// <remarks>
	/// This isn't about how many comments inherit from each other, which has no limit, but about elements in elements, such as what
	/// the path <c>/summary</c> selects for the inside of a summary. Reading and copying them takes more of the stack with each one.
	/// A stack of 1.5 MB has space for over 1,000, or 2,000 in an optimized build (.NET 11.0.1).
	/// </remarks>
	public const int MAX_NESTING = 500;

	/// <summary>
	/// The number of characters that fit on the stack, which is enough for most texts.
	/// </summary>
	private const int STACK_LENGTH = 256;

	/// <summary>
	/// Adds the sources of comments to those of another one that says the same.
	/// </summary>
	/// <param name="comment">The comment to add them to, which consists of inherited nodes.</param>
	/// <param name="same">
	/// All other comments that <see cref="AreEqual"/> is <see langword="true"/> for. Their sources are added in this order.
	/// </param>
	public static void AddSources(XElement comment, List<XElement> same)
	{
		Dictionary<Part, List<SourceList>> inherited = [];
		foreach (XElement other in same)
		{
			for (XNode? node = other.FirstNode; node is not null; node = node.NextNode)
			{
				if (GetPart(node, NameChanges.None) is not Part part || node.Annotation<SourceList>() is not SourceList sources)
				{
					continue;
				}

				if (!inherited.TryGetValue(part, out List<SourceList>? lists))
				{
					lists = new List<SourceList>(same.Count);
					inherited.Add(part, lists);
				}

				lists.Add(sources);
			}
		}

		for (XNode? node = comment.FirstNode; node is not null; node = node.NextNode)
		{
			if (GetPart(node, NameChanges.None) is Part part && inherited.TryGetValue(part, out List<SourceList>? lists))
			{
				AddMissingSources(node, lists);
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
	/// Creates a copy of a comment with other names.
	/// </summary>
	/// <param name="comment">The comment.</param>
	/// <param name="names">The names to change in the copy.</param>
	/// <returns>
	/// The copy. It doesn't describe parameters and type parameters that don't exist with the new names.
	/// </returns>
	public static XElement Copy(XElement comment, NameChanges names)
	{
		return Copy(comment, origin: null, names, inheriting: null, omitted: null);
	}

	/// <summary>
	/// Creates a comment that only inherits, for a member that doesn't have one.
	/// </summary>
	/// <returns>The comment.</returns>
	public static XElement CreateInheriting()
	{
		return new XElement("member", new XElement("inheritdoc"));
	}

	/// <summary>
	/// Describes what an element that stands for a part of another comment needs from there.
	/// </summary>
	/// <param name="inheritdoc">The element, which is still in its comment.</param>
	/// <returns>
	/// The rest of a sentence about a comment that doesn't have it, or <see langword="null"/> if the element stands for everything.
	/// </returns>
	public static string? DescribeMissing(XElement inheritdoc)
	{
		return IsWhole(inheritdoc) ? null
			: GetPath(inheritdoc) is string path ? $"has nothing to inherit at the path '{path}'"
			: GetPart(GetSection(inheritdoc), NameChanges.None) is Part part ? $"has no {part.GetName()} to inherit"
			: "has nothing that fits the element around it";
	}

	/// <summary>
	/// Finds the elements that stand for the documentation of another type or member.
	/// </summary>
	/// <param name="comment">The comment.</param>
	/// <returns>
	/// The elements in the order to replace them in, or <see langword="null"/> if there are none. Those that stand for everything
	/// come last, because they only add what is still missing then.
	/// </returns>
	public static List<XElement>? FindInheritdocs(XElement comment)
	{
		List<XElement>? inheritdocs = null;
		int nested = 0;
		int selecting = 0;
		foreach (XElement element in comment.Descendants())
		{
			if (element.Name.LocalName != "inheritdoc")
			{
				continue;
			}

			inheritdocs ??= [];
			if (element.Parent != comment)
			{
				inheritdocs.Insert(nested++, element);
			}
			else if (GetPath(element) is not null)
			{
				inheritdocs.Insert(nested + selecting++, element);
			}
			else
			{
				inheritdocs.Add(element);
			}
		}

		return inheritdocs;
	}

	/// <summary>
	/// Gets what a comment inherited and what it left out, by where it is from.
	/// </summary>
	/// <remarks>
	/// Two ways can lead to the same source, and only one of them to a comment that has the same part itself. What the comment
	/// inherited in the other way isn't missing, so it doesn't count as left out.
	/// </remarks>
	/// <param name="comment">The comment.</param>
	/// <param name="omitted">The parts that were left out, if any.</param>
	/// <returns>
	/// The names of the elements for each type or member that they were written for, or <see langword="null"/> if there is nothing to
	/// inherit. Those that the comment has something of come first, in the order of the comment.
	/// </returns>
	public static OrderedDictionary<CrefTarget, (List<string> Inherited, List<string> Omitted)>? GetInherited(
		XElement comment,
		List<SourcePart>? omitted)
	{
		OrderedDictionary<CrefTarget, (List<string> Inherited, List<string> Omitted)>? sources = null;
		HashSet<(CrefTarget Source, Part Part)>? inherited = omitted is null ? null : [];
		List<string> known = [];
		for (XNode? node = comment.FirstNode; node is not null; node = node.NextNode)
		{
			string? name = GetName(node);
			bool isRepeated = name is null || known.Contains(name);
			foreach (SourcePart part in GetSources(node))
			{
				_ = inherited?.Add((part.Source, part.Part.GetListed()));
				if (name is null)
				{
					continue;
				}

				// A name that no earlier node has can only be there already if this node has several parts of the same source. There can
				// be many sources with long lists, so the lists are only searched for the others.
				List<string> names = GetNames(ref sources, part.Source).Inherited;
				bool isKnown = isRepeated ? names.Contains(name) : names is [.., string last] && last == name;
				if (!isKnown)
				{
					names.Add(name);
				}
			}

			if (!isRepeated)
			{
				known.Add(name!);
			}
		}

		if (omitted is null)
		{
			return sources;
		}

		HashSet<(CrefTarget Source, string Name)> knownOmitted = [];
		foreach (SourcePart part in omitted)
		{
			if (inherited!.Contains((part.Source, part.Part.GetListed())))
			{
				continue;
			}

			string name = part.Part.GetName();
			if (knownOmitted.Add((part.Source, name)))
			{
				GetNames(ref sources, part.Source).Omitted.Add(name);
			}
		}

		return sources;
	}

	/// <summary>
	/// Gets the path that says which part of another comment an element stands for.
	/// </summary>
	/// <param name="inheritdoc">The element.</param>
	/// <returns>The XPath expression, or <see langword="null"/> if there is none or it is empty.</returns>
	public static string? GetPath(XElement inheritdoc)
	{
		return inheritdoc.Attribute("path")?.Value is string path && !string.IsNullOrWhiteSpace(path) ? path : null;
	}

	/// <summary>
	/// Gets what types or members a node was written for.
	/// </summary>
	/// <param name="node">The node directly below its comment.</param>
	/// <returns>
	/// The types or members, each with the part of its comment, or an empty sequence if the comment with the node wrote all of it.
	/// </returns>
	public static OneOrListOf<SourcePart> GetSources(XNode node)
	{
		return node.Annotation<SourceList>()?.Parts ?? default;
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
			if (SaysAnything(node))
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Adds a <see cref="WrittenElement"/> to each section of a comment that nothing in the XML tells apart from others.
	/// </summary>
	/// <param name="comment">The comment as its author wrote it.</param>
	/// <param name="key">What identifies the comment.</param>
	public static void IdentifySections(XElement comment, object key)
	{
		int exceptions = 0;
		int related = 0;
		for (XNode? node = comment.FirstNode; node is not null; node = node.NextNode)
		{
			if (node is XElement { Name.LocalName: "exception" or "seealso" } section && GetPart(section, NameChanges.None) is null)
			{
				string name = section.Name.LocalName;
				section.AddAnnotation(new WrittenElement(key, name, name == "exception" ? exceptions++ : related++));
			}
		}
	}

	/// <summary>
	/// Creates a copy of what an element of a comment stands for.
	/// </summary>
	/// <remarks>
	/// Without a path, this is everything that the comment doesn't have itself, or what the same element of the other comment says if
	/// the element is inside another one. A path selects exactly what it says, whether the comment already has it or not. Two nodes
	/// that don't follow each other in the other comment have a space between them in the copy.
	/// </remarks>
	/// <param name="inheritdoc">The element, which is still in its comment.</param>
	/// <param name="source">The comment to inherit from, with what it inherits itself.</param>
	/// <param name="origin">
	/// The type or the member that <paramref name="source"/> belongs to, for the nodes in it that aren't inherited themselves.
	/// </param>
	/// <param name="names">The names to change in the copy.</param>
	/// <param name="omitted">
	/// What to add each part to that is only left out because something nearer has it: this comment, or <paramref name="source"/>.
	/// </param>
	/// <param name="sourceOmitted">The parts that <paramref name="source"/> leaves out, if any.</param>
	/// <returns>
	/// The parts to inherit, in their original order, or <see langword="null"/> if the path isn't an expression that selects nodes.
	/// It has no nodes if there is nothing to inherit.
	/// </returns>
	public static XElement? Inherit(
		XElement inheritdoc,
		XElement source,
		CrefTarget origin,
		NameChanges names,
		OmittedParts omitted,
		List<SourcePart>? sourceOmitted)
	{
		if (!IsWhole(inheritdoc))
		{
			return Select(inheritdoc, source, names) is List<XNode> nodes
				? CopySelected(nodes, source, IsNested(inheritdoc), origin, names, omitted, sourceOmitted)
				: null;
		}

		XElement inherited = Copy(source, origin, names, inheriting: inheritdoc.Parent, omitted);
		if (sourceOmitted is not null)
		{
			omitted.AddAll(sourceOmitted, names);
		}

		return inherited;
	}

	/// <summary>
	/// Determines whether an element of a comment stands for anything that another comment says.
	/// </summary>
	/// <param name="inheritdoc">The element, which is still in its comment.</param>
	/// <param name="source">The other comment.</param>
	/// <param name="names">The names that the comment to inherit from has after a change.</param>
	/// <returns><see langword="true"/> if it does; otherwise, <see langword="false"/>.</returns>
	public static bool IsConcerned(XElement inheritdoc, XElement source, NameChanges names)
	{
		if (IsWhole(inheritdoc))
		{
			return true;
		}

		foreach (XNode node in Select(inheritdoc, source, names) ?? [])
		{
			if (SaysAnything(node))
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Determines whether putting nodes in the place of an element would nest more than <see cref="MAX_NESTING"/> elements.
	/// </summary>
	/// <param name="inheritdoc">The element, which is still in its comment.</param>
	/// <param name="inherited">What <see cref="Inherit"/> returned for it.</param>
	/// <returns><see langword="true"/> if it would; otherwise, <see langword="false"/>.</returns>
	public static bool IsNestedTooDeep(XElement inheritdoc, XElement inherited)
	{
		if (!IsNested(inheritdoc) || !inherited.HasElements)
		{
			// Elements that end up directly below the comment are at least as deep in the one that they are from.
			return false;
		}

		int depth = 0;
		for (XElement? parent = inheritdoc.Parent; parent is not null; parent = parent.Parent)
		{
			depth++;
		}

		// This can't call itself for each level, because it is what makes sure that there aren't too many of them.
		XNode node = inherited.FirstNode!;
		while (true)
		{
			if (node is XElement { HasElements: true } element)
			{
				node = element.FirstNode!;
				depth++;
				if (depth > MAX_NESTING)
				{
					return true;
				}

				continue;
			}

			while (node.NextNode is null)
			{
				node = node.Parent!;
				depth--;
				if (node == inherited)
				{
					return false;
				}
			}

			node = node.NextNode;
		}
	}

	/// <summary>
	/// Moves everything in an element to another place, with the annotations.
	/// </summary>
	/// <param name="from">The element, which is empty afterwards.</param>
	/// <param name="before">The element to put the nodes in front of. It can be <paramref name="from"/> itself.</param>
	public static void MoveNodes(XElement from, XElement before)
	{
		XNode? previous = null;
		while (from.FirstNode is XNode node)
		{
			// Adding a node that is still somewhere else would add a copy of it, without the annotations.
			node.Remove();
			if (previous is null)
			{
				before.AddBeforeSelf(node);
			}
			else
			{
				// Finding the place in front of an element means looking at everything else in front of it.
				previous.AddAfterSelf(node);
			}

			previous = node;
		}
	}

	/// <summary>
	/// Gets a comment with other names.
	/// </summary>
	/// <param name="comment">The comment, which has to be a copy that <see cref="Copy(XElement, NameChanges)"/> created.</param>
	/// <param name="names">The names to change.</param>
	/// <returns>
	/// What <see cref="Copy(XElement, NameChanges)"/> returns, or <paramref name="comment"/> itself if nothing in it changes.
	/// </returns>
	public static XElement Rename(XElement comment, NameChanges names)
	{
		return names.IsChanged(comment) ? Copy(comment, names) : comment;
	}

	/// <summary>
	/// Puts what a comment inherits in the place of the element that stands for it.
	/// </summary>
	/// <param name="inheritdoc">The element, which is removed from its comment.</param>
	/// <param name="inherited">
	/// What <see cref="Inherit"/> returned, which is empty afterwards, or <see langword="null"/> if there is nothing to inherit.
	/// </param>
	public static void Replace(XElement inheritdoc, XElement? inherited)
	{
		if (inherited is not null)
		{
			if (IsNested(inheritdoc) && HasDocumentation(inherited))
			{
				XElement section = GetSection(inheritdoc);
				if (section.Annotation<OwnContent>() is null && HasOwnContent(section))
				{
					section.AddAnnotation(OwnContent.Instance);
				}

				List<SourceList> lists = [];
				for (XNode? node = inherited.FirstNode; node is not null; node = node.NextNode)
				{
					if (node.Annotation<SourceList>() is SourceList sources)
					{
						lists.Add(sources);
					}
				}

				AddMissingSources(section, lists);
			}
			else if (!IsNested(inheritdoc))
			{
				RemoveKnown(inheritdoc, inherited);
			}

			MoveNodes(from: inherited, before: inheritdoc);
		}

		inheritdoc.Remove();
	}

	/// <summary>
	/// Adds what types or members other nodes were written for to a node.
	/// </summary>
	/// <param name="node">The node to add them to. What it already has comes first, and isn't added again.</param>
	/// <param name="inherited">The sources of each of the other nodes, in the order to add them in.</param>
	private static void AddMissingSources(XNode node, List<SourceList> inherited)
	{
		SourceList? own = node.Annotation<SourceList>();
		SourceList? previous = own;
		OneOrListOf<SourcePart> missing = default;
		HashSet<SourcePart>? known = null;
		foreach (SourceList sources in inherited)
		{
			// Comments that say the same often inherited it from the same sources, and the nodes of one comment share their list.
			if (sources == previous || sources.HasSameParts(own))
			{
				continue;
			}

			previous = sources;
			if (known is null)
			{
				known = [];
				foreach (SourcePart source in GetSources(node))
				{
					_ = known.Add(source);
				}
			}

			foreach (SourcePart source in sources.Parts)
			{
				if (known.Add(source))
				{
					missing = missing.Add(source);
				}
			}
		}

		if (missing.Count == 0)
		{
			return;
		}

		// Other nodes can share the list that the node has now, so that one has to stay the same.
		OneOrListOf<SourcePart> all = default;
		foreach (SourcePart source in GetSources(node))
		{
			all = all.Add(source);
		}

		foreach (SourcePart source in missing)
		{
			all = all.Add(source);
		}

		node.RemoveAnnotations<SourceList>();
		node.AddAnnotation(new SourceList(all));
	}

	/// <summary>
	/// Adds a part that a comment leaves out for each type or member that it was written for.
	/// </summary>
	/// <param name="omitted">What to add it to.</param>
	/// <param name="node">The node of the comment to inherit from.</param>
	/// <param name="origin">The type or the member that the comment belongs to, or <see langword="null"/> if it doesn't matter.</param>
	/// <param name="part">The part that the node belongs to, with the names of the comment that inherits.</param>
	/// <param name="names">The names to change.</param>
	private static void AddOmitted(OmittedParts omitted, XNode node, CrefTarget? origin, Part part, NameChanges names)
	{
		if (origin is not null && IsOwn(node))
		{
			omitted.Add(new SourcePart(origin, part));
		}

		foreach (SourcePart known in GetSources(node))
		{
			omitted.Add(known.Rename(names));
		}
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
	/// Creates a copy of what one comment has and another one doesn't.
	/// </summary>
	/// <param name="source">The comment to copy from.</param>
	/// <param name="origin">
	/// The type or the member that <paramref name="source"/> belongs to, for the nodes in it that aren't inherited themselves, or
	/// <see langword="null"/> if the copy is for the same one.
	/// </param>
	/// <param name="names">The names to change in the copy.</param>
	/// <param name="inheriting">
	/// The comment that inherits, whose own parts are left out of the copy, or <see langword="null"/> to copy every part.
	/// </param>
	/// <param name="omitted">
	/// What to add each part to that is only left out because <paramref name="inheriting"/> has it, or <see langword="null"/> if
	/// that doesn't matter. What <paramref name="inheriting"/> has no use for, such as the description of a parameter that is missing
	/// there, isn't added.
	/// </param>
	/// <returns>The parts, in their original order. It has no nodes if there are none.</returns>
	private static XElement Copy(
		XElement source,
		CrefTarget? origin,
		NameChanges names,
		XElement? inheriting,
		OmittedParts? omitted)
	{
		HashSet<Part> own = inheriting is null ? [] : GetParts(inheriting);
		bool includesText = !own.Contains(Part.Text) && GetParts(source).Contains(Part.Text);
		XElement copy = new(source.Name);
		for (XNode? node = source.FirstNode; node is not null; node = node.NextNode)
		{
			if (node is XElement section
				&& !DocumentationReader.IsPartOfText(section.Name.LocalName)
				&& (IsEmpty(section) || !names.IsKept(section.Name.LocalName, section.Attribute("name")?.Value)))
			{
				continue;
			}

			Part? part = GetPart(node, names);
			if (part is Part known && own.Contains(known))
			{
				if (omitted is not null)
				{
					AddOmitted(omitted, node, origin, known, names);
				}

				continue;
			}

			XNode? copied = node switch
			{
				XElement element when includesText || !DocumentationReader.IsPartOfText(element.Name.LocalName)
					=> CopyElement(element, names),
				XText characters when includesText => new XText(characters.Value),
				_ => null,
			};
			if (copied is not null)
			{
				SetSources(copied, node, origin, part, names);
				copy.Add(copied);
			}
		}

		return copy;
	}

	/// <summary>
	/// Creates a copy of an element.
	/// </summary>
	/// <param name="element">The element.</param>
	/// <param name="names">The names to change in the copy.</param>
	/// <returns>The copy, whose attributes still have their annotations. It also still says which element it is a copy of.</returns>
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

		if (element.Annotation<WrittenElement>() is WrittenElement written)
		{
			copy.AddAnnotation(written);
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
	/// Creates a copy of the nodes that an element of a comment stands for.
	/// </summary>
	/// <param name="nodes">The nodes, which can be at any depth.</param>
	/// <param name="source">The comment that they are in.</param>
	/// <param name="isNested">Whether the copy is for the inside of an element, where a description is only text.</param>
	/// <param name="origin">The type or the member that <paramref name="source"/> belongs to.</param>
	/// <param name="names">The names to change in the copy.</param>
	/// <param name="omitted">What to add to that <paramref name="source"/> leaves out of the same parts.</param>
	/// <param name="sourceOmitted">The parts that <paramref name="source"/> leaves out, if any.</param>
	/// <returns>The copy. It has no nodes if nothing was selected that a result would have.</returns>
	private static XElement CopySelected(
		List<XNode> nodes,
		XElement source,
		bool isNested,
		CrefTarget origin,
		NameChanges names,
		OmittedParts omitted,
		List<SourcePart>? sourceOmitted)
	{
		XElement copy = new(source.Name);
		HashSet<Part> parts = [];
		XNode? previous = null;
		XNode? previousSection = null;
		SourceList? sources = null;
		foreach (XNode node in nodes)
		{
			XNode section = node.Parent == source ? node : GetSection(node);
			if (node == section
				&& node is XElement whole
				&& (IsEmpty(whole) || !(isNested || names.IsKept(whole.Name.LocalName, whole.Attribute("name")?.Value))))
			{
				continue;
			}

			if (previous is not null && previous.NextNode != node)
			{
				copy.Add(new XText(" "));
			}

			XNode copied = node is XElement element ? CopyElement(element, names) : new XText(((XText)node).Value);
			if (section != previousSection)
			{
				// A path can select many nodes of one element, and a long list for each of them would take a lot of memory.
				sources = GetCopiedSources(section, origin, GetPart(section, names), names);
				previousSection = section;
			}

			copied.AddAnnotation(sources!);
			copy.Add(copied);
			previous = node;
			if (GetPart(section, NameChanges.None) is Part part)
			{
				_ = parts.Add(part);
			}
		}

		foreach (SourcePart known in sourceOmitted ?? [])
		{
			if (parts.Contains(known.Part))
			{
				omitted.Add(known.Rename(names));
			}
		}

		// Nobody knows what an include that failed would have added. It could have been selected, so the result has to report it.
		foreach (XElement element in source.Elements())
		{
			if (element.Name.LocalName == "include" && !nodes.Contains(element))
			{
				copy.Add(CopyElement(element, names));
			}
		}

		return copy;
	}

	/// <summary>
	/// Gets what type or member a copy of a node was written for.
	/// </summary>
	/// <param name="node">The node directly below its comment that is copied, or that has what is copied in it.</param>
	/// <param name="origin">
	/// The type or the member that the comment belongs to, or <see langword="null"/> if the copy is for the same one.
	/// </param>
	/// <param name="part">The part that <paramref name="node"/> belongs to, with the changed names, if it is one.</param>
	/// <param name="names">The names to change.</param>
	/// <returns>
	/// The sources, or <see langword="null"/> if the copy is for the same type or member and nothing in the node is inherited.
	/// </returns>
	private static SourceList? GetCopiedSources(XNode node, CrefTarget? origin, Part? part, NameChanges names)
	{
		SourceList? known = node.Annotation<SourceList>()?.Rename(names);
		if (origin is null || !IsOwn(node))
		{
			return known;
		}

		OneOrListOf<SourcePart> sources = default(OneOrListOf<SourcePart>)
			.Add(new SourcePart(origin, part ?? new Part((node as XElement)?.Name.LocalName ?? "", Subject: null)));
		foreach (SourcePart source in known?.Parts ?? default)
		{
			sources = sources.Add(source);
		}

		return new SourceList(sources);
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
		return GetPart(node, NameChanges.None) is Part part ? part.GetName()
			: node is XElement { Name.LocalName: not "include" } element ? element.Name.LocalName
			: null;
	}

	/// <summary>
	/// Gets the lists with the names of the elements from one source.
	/// </summary>
	/// <param name="sources">The lists for each source, which are created for the first one.</param>
	/// <param name="source">The type or the member that the elements were written for.</param>
	/// <returns>The lists, which are empty if the source is a new one.</returns>
	private static (List<string> Inherited, List<string> Omitted) GetNames(
		ref OrderedDictionary<CrefTarget, (List<string> Inherited, List<string> Omitted)>? sources,
		CrefTarget source)
	{
		sources ??= [];
		if (!sources.TryGetValue(source, out (List<string> Inherited, List<string> Omitted) names))
		{
			names = ([], []);
			sources.Add(source, names);
		}

		return names;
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
	/// Gets the element directly below a comment that has a node in it.
	/// </summary>
	/// <param name="node">The node, which isn't directly below the comment itself.</param>
	/// <returns>The element.</returns>
	private static XElement GetSection(XNode node)
	{
		XElement section = node.Parent!;
		while (section.Parent is XElement { Parent: not null } parent)
		{
			section = parent;
		}

		return section;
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
	/// Gets the elements with a <see cref="WrittenElement"/> that a comment has directly below it.
	/// </summary>
	/// <param name="inheritdoc">An element directly below the comment.</param>
	/// <returns>
	/// The first copy of each element, and whether it is behind <paramref name="inheritdoc"/>.
	/// </returns>
	private static Dictionary<WrittenElement, (XElement Element, bool IsBehind)> GetWritten(XElement inheritdoc)
	{
		Dictionary<WrittenElement, (XElement Element, bool IsBehind)> known = [];
		bool isBehind = false;
		for (XNode? node = inheritdoc.Parent!.FirstNode; node is not null; node = node.NextNode)
		{
			isBehind |= node == inheritdoc;
			if (node is XElement element && element.Annotation<WrittenElement>() is WrittenElement written)
			{
				_ = known.TryAdd(written, (element, isBehind));
			}
		}

		return known;
	}

	/// <summary>
	/// Determines whether the author of a comment wrote anything in an element that is inherited at least in part.
	/// </summary>
	/// <param name="element">The element. What it inherits doesn't have to be complete yet.</param>
	/// <returns>
	/// <see langword="false"/> if all that it has is inherited or stands for something else; otherwise, <see langword="true"/>.
	/// </returns>
	private static bool HasOwnContent(XElement element)
	{
		for (XNode? node = element.FirstNode; node is not null; node = node.NextNode)
		{
			bool isOwn = node.Annotation<SourceList>() is null && node switch
			{
				XText text => !string.IsNullOrWhiteSpace(text.Value),
				XElement { HasElements: true } child => HasOwnContent(child),
				XElement child => child.Name.LocalName is not ("include" or "inheritdoc"),
				_ => false,
			};
			if (isOwn)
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
	/// Determines whether an element stands for something in the place of a text, and not for parts of the comment.
	/// </summary>
	/// <param name="inheritdoc">The element, which is still in its comment.</param>
	/// <returns><see langword="true"/> if it is inside another element; otherwise, <see langword="false"/>.</returns>
	private static bool IsNested(XElement inheritdoc)
	{
		return inheritdoc.Parent!.Parent is not null;
	}

	/// <summary>
	/// Determines whether the comment that has a node wrote it, or anything in it.
	/// </summary>
	/// <param name="node">The node directly below the comment.</param>
	/// <returns><see langword="false"/> if all of it is inherited; otherwise, <see langword="true"/>.</returns>
	private static bool IsOwn(XNode node)
	{
		return node.Annotation<SourceList>() is null || node.Annotation<OwnContent>() is not null;
	}

	/// <summary>
	/// Determines whether an element stands for everything that another comment says.
	/// </summary>
	/// <param name="inheritdoc">The element, which is still in its comment.</param>
	/// <returns>
	/// <see langword="false"/> if it only stands for a part of that, because it has a path or is inside another element; otherwise,
	/// <see langword="true"/>.
	/// </returns>
	private static bool IsWhole(XElement inheritdoc)
	{
		return !IsNested(inheritdoc) && GetPath(inheritdoc) is null;
	}

	/// <summary>
	/// Removes each element that a comment would get twice, although its author only asked for it once.
	/// </summary>
	/// <remarks>
	/// <para>
	/// With two elements in each comment of a hierarchy that bring the same one, the number of its copies would double at each level.
	/// Only a copy of the same <see cref="WrittenElement"/> is removed, never another element with the same text.
	/// </para>
	/// <para>
	/// Every element that inherits brings all includes that failed, whatever it stands for, so only the first copy of them stays.
	/// Other sections come twice if two elements stand for everything, and what was inherited first stays. What a path selects is
	/// always added, and if a source has a section twice because of that, so does a comment that inherits from it.
	/// </para>
	/// </remarks>
	/// <param name="inheritdoc">The element directly below its comment that is going to be replaced.</param>
	/// <param name="inherited">What to replace it with. An include that stays gets the sources of those that are removed.</param>
	private static void RemoveKnown(XElement inheritdoc, XElement inherited)
	{
		Dictionary<WrittenElement, (XElement Element, bool IsBehind)>? known = null;
		bool isWhole = IsWhole(inheritdoc);
		XNode? next;
		for (XNode? node = inherited.FirstNode; node is not null; node = next)
		{
			next = node.NextNode;
			if (node is not XElement element || element.Annotation<WrittenElement>() is not WrittenElement written)
			{
				continue;
			}

			bool isInclude = element.Name.LocalName == "include";
			if (!isInclude && !isWhole)
			{
				continue;
			}

			known ??= GetWritten(inheritdoc);
			if (!isInclude)
			{
				if (known.ContainsKey(written))
				{
					element.Remove();
				}

				continue;
			}

			if (known.TryAdd(written, (element, false)))
			{
				continue;
			}

			(XElement existing, bool isBehind) = known[written];
			(XElement kept, XElement removed) = isBehind ? (element, existing) : (existing, element);
			known[written] = (kept, false);
			if ((IsOwn(kept) || IsOwn(removed)) && kept.Annotation<OwnContent>() is null)
			{
				kept.AddAnnotation(OwnContent.Instance);
			}

			if (removed.Annotation<SourceList>() is SourceList sources)
			{
				AddMissingSources(kept, [sources]);
			}

			removed.Remove();
		}
	}

	/// <summary>
	/// Determines whether a result has anything of a node.
	/// </summary>
	/// <param name="node">The node.</param>
	/// <returns>
	/// <see langword="false"/> for whitespace and for elements that are left out because they have no text; otherwise,
	/// <see langword="true"/>.
	/// </returns>
	private static bool SaysAnything(XNode node)
	{
		return node is XText text ? !string.IsNullOrWhiteSpace(text.Value) : node is XElement element && !IsEmpty(element);
	}

	/// <summary>
	/// Finds what an element that only stands for a part of another comment means there.
	/// </summary>
	/// <param name="inheritdoc">The element, which is still in its comment.</param>
	/// <param name="source">The other comment.</param>
	/// <param name="names">The names that the comment to inherit from has after a change.</param>
	/// <returns>
	/// The nodes that the path selects, or those in the same element as the one around <paramref name="inheritdoc"/> if it has no
	/// path. It is <see langword="null"/> if the path isn't an expression that selects nodes.
	/// </returns>
	private static List<XNode>? Select(XElement inheritdoc, XElement source, NameChanges names)
	{
		List<XNode> nodes = [];
		if (GetPath(inheritdoc) is not string path)
		{
			Part? part = GetPart(GetSection(inheritdoc), NameChanges.None);
			for (XNode? node = source.FirstNode; node is not null && part is not null; node = node.NextNode)
			{
				if (GetPart(node, names) != part)
				{
					continue;
				}

				if (part == Part.Text)
				{
					nodes.Add(node);
				}
				else
				{
					nodes.AddRange(((XElement)node).Nodes());
				}
			}

			return nodes;
		}

		try
		{
			// The element of the comment isn't in a document, so it is the root, and an absolute path starts at its content.
			if (source.XPathEvaluate(path) is not IEnumerable<object> selected)
			{
				return null;
			}

			foreach (object item in selected)
			{
				if (item is XElement or XText && item != source)
				{
					nodes.Add((XNode)item);
				}
			}

			return nodes;
		}
		catch (Exception exception) when (exception is XPathException or NotSupportedException)
		{
			// The expression is malformed, or uses something that needs a document or a context, such as id() or a variable.
			return null;
		}
	}

	/// <summary>
	/// Adds what type or member a node was written for to a copy of it.
	/// </summary>
	/// <param name="copy">The copy, which doesn't have any annotations yet.</param>
	/// <param name="node">The node directly below its comment that was copied.</param>
	/// <param name="origin">
	/// The type or the member that the comment belongs to, or <see langword="null"/> if the copy is for the same one.
	/// </param>
	/// <param name="part">The part that <paramref name="node"/> belongs to, with the changed names, if it is one.</param>
	/// <param name="names">The names to change.</param>
	private static void SetSources(XNode copy, XNode node, CrefTarget? origin, Part? part, NameChanges names)
	{
		if (origin is null && node.Annotation<OwnContent>() is OwnContent own)
		{
			copy.AddAnnotation(own);
		}

		if (GetCopiedSources(node, origin, part, names) is SourceList sources)
		{
			copy.AddAnnotation(sources);
		}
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
		/// The type arguments by the names of the type parameters, or <see langword="null"/> if the type has no type arguments.
		/// </value>
		public Dictionary<string, TypeArgument>? TypeArguments { get; init; }

		/// <summary>
		/// Gets the new names of the type parameters of a method.
		/// </summary>
		/// <value>The new names by the old ones, or <see langword="null"/> if all of them stay the same.</value>
		public Dictionary<string, string>? TypeParameters { get; init; }

		/// <summary>
		/// Determines whether a copy of a comment with the new names is different from the comment.
		/// </summary>
		/// <param name="comment">The comment.</param>
		/// <returns>
		/// <see langword="true"/> if a name in it changes, or if it describes something that is missing in the inheriting type or
		/// member; otherwise, <see langword="false"/>.
		/// </returns>
		public bool IsChanged(XElement comment)
		{
			for (XNode? node = comment.FirstNode; node is not null; node = node.NextNode)
			{
				if (node is XElement section && !this.IsKept(section.Name.LocalName, section.Attribute("name")?.Value))
				{
					return true;
				}
			}

			return this is not { Parameters: null, TypeArguments: null, TypeParameters: null } && this.IsContentChanged(comment);
		}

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
					?? this.TypeArguments?.GetValueOrDefault(name)?.Name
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
				? this.TypeArguments.GetValueOrDefault(name)?.Name
				: null;
		}

		/// <summary>
		/// Determines whether the inheriting type or member has what a section describes.
		/// </summary>
		/// <param name="element">The name of the element in the comment to inherit from.</param>
		/// <param name="name">The name before the change, or <see langword="null"/> if the element doesn't have one.</param>
		/// <returns>
		/// <see langword="false"/> if it describes a parameter or a type parameter that is missing there; otherwise,
		/// <see langword="true"/>.
		/// </returns>
		public bool IsKept(string element, string? name)
		{
			if (element is not ("param" or "typeparam") || name is null)
			{
				return true;
			}

			if (element == "param")
			{
				return this.KnownParameters?.Contains(this.GetName(element, name)) ?? true;
			}

			if (this.TypeArguments is not null
				&& this.TypeArguments.TryGetValue(name, out TypeArgument? argument)
				&& !argument.IsTypeParameter)
			{
				// Nobody can choose the type anymore, so there is nothing to describe.
				return false;
			}

			return this.KnownTypeParameters?.Contains(this.GetName(element, name)) ?? true;
		}

		/// <summary>
		/// Determines whether an element has a name in it that changes.
		/// </summary>
		/// <param name="element">The element, whose own name doesn't count.</param>
		/// <returns><see langword="true"/> if it has one; otherwise, <see langword="false"/>.</returns>
		private bool IsContentChanged(XElement element)
		{
			if (!element.HasElements)
			{
				return false;
			}

			for (XNode? node = element.FirstNode; node is not null; node = node.NextNode)
			{
				if (node is not XElement child)
				{
					continue;
				}

				if (this.GetTypeArgument(child) is not null || this.IsContentChanged(child))
				{
					return true;
				}

				for (XAttribute? attribute = child.FirstAttribute; attribute is not null; attribute = attribute.NextAttribute)
				{
					if (attribute.Name.LocalName == "name"
						&& this.GetName(child.Name.LocalName, attribute.Value) != attribute.Value)
					{
						return true;
					}
				}
			}

			return false;
		}
	}

	/// <summary>
	/// Represents the parts that a comment doesn't inherit because something nearer already has them.
	/// </summary>
	/// <remarks>
	/// Interfaces that derive from each other leave out the same parts again and again, and each part is only kept once.
	/// </remarks>
	internal sealed class OmittedParts
	{
		private HashSet<SourcePart>? _known;
		private (List<SourcePart> Parts, NameChanges Names) _previous;

		/// <summary>
		/// Gets the parts in the order that they were first added in.
		/// </summary>
		/// <value>The parts, or <see langword="null"/> if there are none.</value>
		public List<SourcePart>? Parts { get; private set; }

		/// <summary>
		/// Adds a part, unless it is already there.
		/// </summary>
		/// <param name="part">The part.</param>
		public void Add(SourcePart part)
		{
			_known ??= [];
			if (_known.Add(part))
			{
				this.Parts ??= [];
				this.Parts.Add(part);
			}
		}

		/// <summary>
		/// Adds the parts that a comment to inherit from leaves out itself, unless they are already there.
		/// </summary>
		/// <param name="parts">The parts, which never change.</param>
		/// <param name="names">The names to change. Parts that don't exist with the new names aren't added.</param>
		public void AddAll(List<SourcePart> parts, NameChanges names)
		{
			// Comments that inherit from the same ones often leave out the same parts in the same order. Comparing them is much cheaper
			// than looking for each one.
			if (names == _previous.Names
				&& CollectionsMarshal.AsSpan(parts).SequenceEqual(CollectionsMarshal.AsSpan(_previous.Parts)))
			{
				return;
			}

			_previous = (parts, names);
			foreach (SourcePart part in parts)
			{
				if (names.IsKept(part.Part.Element, part.Part.Subject as string))
				{
					this.Add(part.Rename(names));
				}
			}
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
	internal readonly record struct Part(string Element, object? Subject)
	{
		/// <summary>
		/// Gets the part that all text outside every element belongs to.
		/// </summary>
		/// <value>The part.</value>
		public static Part Text => new("", Subject: null);

		/// <summary>
		/// Gets what every part that a result doesn't tell apart from this one has in common.
		/// </summary>
		/// <returns>The part, without its subject if a result only has the name of the element.</returns>
		public Part GetListed()
		{
			return this.Element is "exception" or "param" or "typeparam" ? this : new Part(this.Element, Subject: null);
		}

		/// <summary>
		/// Gets the name of the part in the form that results have it in.
		/// </summary>
		/// <remarks>
		/// The name of an exception is only final after <see cref="CrefTarget.Distinguish"/> was called.
		/// </remarks>
		/// <returns>The name of the element, with what it is about if an answer can have it several times.</returns>
		public string GetName()
		{
			return this.Element switch
			{
				"" => "text",
				"param" or "typeparam" when this.Subject is string name => $"{this.Element} {name}",
				"exception" when this.Subject is not null =>
					$"exception {DocumentationReader.GetExceptionType(this.Subject as CrefTarget, this.Subject as string ?? "")}",
				_ => this.Element,
			};
		}
	}

	/// <summary>
	/// Represents a part of a comment together with the type or the member that it was written for.
	/// </summary>
	/// <param name="Source">The type or the member.</param>
	/// <param name="Part">The part of its comment, with the names of the comment that inherits it or leaves it out.</param>
	internal sealed record SourcePart(CrefTarget Source, Part Part)
	{
		/// <summary>
		/// Gets the same part with other names.
		/// </summary>
		/// <param name="names">The names to change.</param>
		/// <returns>The part, which is this instance if nothing changes.</returns>
		public SourcePart Rename(NameChanges names)
		{
			if (this.Part is not ("param" or "typeparam", string name))
			{
				return this;
			}

			string changed = names.GetName(this.Part.Element, name);

			return changed == name ? this : this with { Part = new Part(this.Part.Element, changed) };
		}
	}

	/// <summary>
	/// Represents the annotation of an inherited node, which says what types or members it was written for.
	/// </summary>
	/// <remarks>
	/// An instance never changes, so a copy of a node shares the one of the original unless a name in it is different. A hierarchy can
	/// pass the same long list on through many comments.
	/// </remarks>
	private sealed class SourceList
	{
		/// <summary>
		/// Gets the types or members, each with the part of its comment.
		/// </summary>
		/// <value>The sources in a fixed order, of which there is at least one. Nothing can be added to them.</value>
		public OneOrListOf<SourcePart> Parts { get; }

		/// <summary>
		/// Initializes a new <see cref="SourceList"/> instance with the sources of a node.
		/// </summary>
		/// <param name="parts">The sources, which nothing else uses.</param>
		public SourceList(OneOrListOf<SourcePart> parts)
		{
			this.Parts = parts;
		}

		/// <summary>
		/// Determines whether another list has the same sources in the same order.
		/// </summary>
		/// <param name="other">The other list, or <see langword="null"/> if there is none.</param>
		/// <returns>
		/// <see langword="true"/> if it does; otherwise, <see langword="false"/>, also if only the order is different.
		/// </returns>
		public bool HasSameParts(SourceList? other)
		{
			if (other is null || other.Parts.Count != this.Parts.Count)
			{
				return false;
			}

			OneOrListOf<SourcePart>.Enumerator others = other.Parts.GetEnumerator();
			foreach (SourcePart part in this.Parts)
			{
				if (!others.MoveNext() || others.Current != part)
				{
					return false;
				}
			}

			return true;
		}

		/// <summary>
		/// Gets the same sources with other names.
		/// </summary>
		/// <param name="names">The names to change.</param>
		/// <returns>The sources, which is this instance if nothing changes.</returns>
		public SourceList Rename(NameChanges names)
		{
			if (names is { Parameters: null, TypeArguments: null, TypeParameters: null })
			{
				return this;
			}

			bool isChanged = false;
			foreach (SourcePart part in this.Parts)
			{
				isChanged |= part.Rename(names) != part;
			}

			if (!isChanged)
			{
				return this;
			}

			OneOrListOf<SourcePart> renamed = default;
			foreach (SourcePart part in this.Parts)
			{
				renamed = renamed.Add(part.Rename(names));
			}

			return new SourceList(renamed);
		}
	}

	/// <summary>
	/// Represents what a type parameter of a type stands for in a hierarchy.
	/// </summary>
	/// <remarks>
	/// Most comments don't mention any type parameter, so the name is only created if one does. It can be extremely long: if each
	/// interface derives from the next one with <c>Dictionary&lt;T, T&gt;</c>, it doubles at each level.
	/// </remarks>
	internal sealed class TypeArgument
	{
		private static readonly SymbolDisplayFormat s_format = new(
			typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
			genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
			miscellaneousOptions: SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
				| SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

		private readonly ITypeSymbol _type;
		private string? _name;

		/// <summary>
		/// Gets a value that indicates whether this is a type parameter itself.
		/// </summary>
		/// <value><see langword="true"/> if it is; otherwise, <see langword="false"/>.</value>
		public bool IsTypeParameter => _type is ITypeParameterSymbol;

		/// <summary>
		/// Gets the name of the type in the form that a text has it in.
		/// </summary>
		/// <value>The name with its own type arguments, but without namespaces.</value>
		public string Name => _name ??= _type.ToDisplayString(s_format);

		/// <summary>
		/// Initializes a new <see cref="TypeArgument"/> instance for a type.
		/// </summary>
		/// <param name="type">The type.</param>
		public TypeArgument(ITypeSymbol type)
		{
			_type = type;
		}
	}

	/// <summary>
	/// Represents the annotation of an element that has inherited text, but not only that.
	/// </summary>
	private sealed class OwnContent
	{
		/// <summary>
		/// Gets the only instance, because the annotations for the inherited text say everything else.
		/// </summary>
		/// <value>The instance.</value>
		public static OwnContent Instance { get; } = new();

		/// <summary>
		/// Initializes a new <see cref="OwnContent"/> instance.
		/// </summary>
		private OwnContent()
		{
		}
	}
}
