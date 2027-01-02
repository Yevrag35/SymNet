using System.Collections.Concurrent;
using System.Xml.Linq;
using System.Xml.XPath;

namespace SymNet.Analysis;

/// <summary>
/// Finds out which includes in included files the compiler can't replace without ending the process or losing the comment.
/// </summary>
/// <remarks>
/// <para>
/// What an include selects can have includes too, in the same file or in others. The compiler replaces them with methods that call
/// each other, so a long row of them overflows the stack, which ends the process. If each one needs the next one twice, the text
/// doubles every time. How deep the elements of each file are says nothing about either, and the compiler has no limit for them.
/// </para>
/// <para>
/// So this follows an include before the compiler does, in the same way, but without copying anything. Whether an include is
/// replaced only depends on the files, and not on the comment that leads to it or on what was asked before.
/// </para>
/// <para>
/// It also finds a path that .NET can't evaluate because it calls <c>id()</c>. The compiler doesn't catch the exception for that, so
/// it would return nothing for a comment that leads to such an include.
/// </para>
/// </remarks>
internal sealed class NestedIncludes
{
	private readonly Dictionary<XElement, IncludedContent> _contents = [];

	// An element is only the same one again if it is in the same document, so these stay until everything is followed.
	private readonly Dictionary<string, XDocument?> _documents = [];
	private readonly IncludedFiles _files;
	private readonly SnapshotXmlResolver _resolver;

	/// <summary>
	/// Initializes a new <see cref="NestedIncludes"/> instance to follow one include.
	/// </summary>
	/// <param name="resolver">The resolver of the project that needs the include.</param>
	/// <param name="files">The included files of the solution.</param>
	private NestedIncludes(SnapshotXmlResolver resolver, IncludedFiles files)
	{
		_files = files;
		_resolver = resolver;
	}

	/// <summary>
	/// Finds out whether the compiler can replace an include in a file, and each one that it then gets to.
	/// </summary>
	/// <param name="key">The include.</param>
	/// <param name="resolver">The resolver of the project that needs it.</param>
	/// <param name="files">The included files of the solution.</param>
	/// <param name="results">
	/// Gets <see langword="true"/> for each include that the compiler has to leave as it is, and <see langword="false"/> for each other
	/// one. It has a result for <paramref name="key"/> afterwards.
	/// </param>
	public static void Follow(
		Key key,
		SnapshotXmlResolver resolver,
		IncludedFiles files,
		ConcurrentDictionary<Key, bool> results)
	{
		NestedIncludes includes = new(resolver, files);
		Stack<NestedInclude> remaining = [];
		int index = 0;
		foreach (XElement element in includes.GetDocument(key.File)?.Descendants("include") ?? [])
		{
			if (index++ == key.Index)
			{
				remaining.Push(new NestedInclude(element, key.File, Depth: 0));
				break;
			}
		}

		while (remaining.TryPop(out NestedInclude include))
		{
			// The compiler doesn't ask about an include that doesn't name a file.
			_ = SnapshotXmlResolver.GetWrittenFile(include.Element, out index);
			Key current = key with { File = include.File, Index = index };
			if (index < 0 || results.ContainsKey(current))
			{
				continue;
			}

			// The place in its own file counts, because a comment can include all of that file.
			long size = 0;
			IncludedContent content = includes.GetContent(include);
			bool mustLeave = content.IsUnsupported
				|| includes.IsExcessive(include with { Depth = GetDepth(include.Element) }, outer: 0, ref size);
			results[current] = mustLeave;
			if (!mustLeave)
			{
				foreach (NestedInclude inner in content.Includes)
				{
					remaining.Push(inner);
				}
			}
		}

		// An include in source that looks as if it had a number isn't in any of the files.
		_ = results.TryAdd(key, false);
	}

	/// <summary>
	/// Adds every include in an element, and finds out how many elements are inside each other.
	/// </summary>
	/// <param name="root">The element, which can be an include itself.</param>
	/// <param name="file">The full path of the file that it is in.</param>
	/// <param name="includes">The list to add the includes to.</param>
	/// <returns>The largest number of elements inside each other, with <paramref name="root"/>.</returns>
	private static int AddIncludes(XElement root, string file, List<NestedInclude> includes)
	{
		int deepest = 1;
		int depth = 1;
		XNode node = root;
		while (true)
		{
			if (node is XElement element)
			{
				deepest = Math.Max(deepest, depth);
				if (element.Name == "include")
				{
					includes.Add(new NestedInclude(element, file, depth));
				}

				if (element.HasElements)
				{
					node = element.FirstNode!;
					depth++;

					continue;
				}
			}

			while (node != root && node.NextNode is null)
			{
				node = node.Parent!;
				depth--;
			}

			if (node == root)
			{
				return deepest;
			}

			node = node.NextNode!;
		}
	}

	/// <summary>
	/// Gets the number of elements that an element is in, including itself.
	/// </summary>
	/// <param name="element">The element.</param>
	/// <returns>The number, which is 1 for the root of a file.</returns>
	private static int GetDepth(XElement element)
	{
		int depth = 1;
		for (XElement? parent = element.Parent; parent is not null; parent = parent.Parent)
		{
			depth++;
		}

		return depth;
	}

	/// <summary>
	/// Gets what an include selects, which is only evaluated once.
	/// </summary>
	/// <param name="include">The include.</param>
	/// <returns>The content, which is empty if the compiler can't replace the include.</returns>
	private IncludedContent GetContent(NestedInclude include)
	{
		if (!_contents.TryGetValue(include.Element, out IncludedContent? content))
		{
			content = this.ReadContent(include);
			_contents.Add(include.Element, content);
		}

		return content;
	}

	/// <summary>
	/// Gets the XML of a file.
	/// </summary>
	/// <param name="path">The full path of the file.</param>
	/// <returns>The document, or <see langword="null"/> if the compiler can't use the file.</returns>
	private XDocument? GetDocument(string path)
	{
		if (!_documents.TryGetValue(path, out XDocument? document))
		{
			document = _files.GetDocument(path);
			_documents.Add(path, document);
		}

		return document;
	}

	/// <summary>
	/// Determines whether an include stands for too much, with everything that is included for it in turn.
	/// </summary>
	/// <remarks>
	/// This calls itself for each include in another one, but every call adds to the depth, and it stops at the limit. What is left
	/// of an include that leads back to itself is the element, as it is for the compiler.
	/// </remarks>
	/// <param name="include">The include.</param>
	/// <param name="outer">The number of elements around the one that <paramref name="include"/> counts its depth from.</param>
	/// <param name="size">The size of everything that was included so far, which this adds to.</param>
	/// <returns><see langword="true"/> if it exceeds a limit; otherwise, <see langword="false"/>.</returns>
	private bool IsExcessive(NestedInclude include, int outer, ref long size)
	{
		IncludedContent content = this.GetContent(include);
		if (content.IsInProgress)
		{
			return false;
		}

		outer += include.Depth - 1 + DocumentationLimits.INCLUDE_NESTING;
		size += content.Size;
		if (outer + content.Nesting > DocumentationLimits.MAX_INCLUDED_NESTING || size > DocumentationLimits.MAX_COMMENT_SIZE)
		{
			return true;
		}

		content.IsInProgress = true;
		bool isExcessive = false;
		for (int i = 0; !isExcessive && i < content.Includes.Count; i++)
		{
			isExcessive = this.IsExcessive(content.Includes[i], outer, ref size);
		}

		content.IsInProgress = false;

		return isExcessive;
	}

	/// <summary>
	/// Finds out what an include selects.
	/// </summary>
	/// <param name="include">The include.</param>
	/// <returns>
	/// The content, which is empty if the compiler can't replace the include. If it is larger than the limit, the rest is missing.
	/// </returns>
	private IncludedContent ReadContent(NestedInclude include)
	{
		if (SnapshotXmlResolver.GetWrittenFile(include.Element, out _) is not string file
			|| include.Element.Attribute("path")?.Value is not string path
			|| _resolver.FindFile(file, include.File) is not string target
			|| this.GetDocument(target) is not XDocument document)
		{
			return new IncludedContent();
		}

		IncludedContent content = new();
		try
		{
			foreach (XElement selected in document.XPathSelectElements(path))
			{
				content.Size += DocumentationInheritance.Measure(
					selected,
					DocumentationInheritance.NameChanges.None,
					DocumentationLimits.MAX_COMMENT_SIZE);
				if (content.Size > DocumentationLimits.MAX_COMMENT_SIZE)
				{
					break;
				}

				content.Nesting = Math.Max(content.Nesting, AddIncludes(selected, target, content.Includes));
			}
		}
		catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or XPathException)
		{
			// The path is wrong or selects something other than elements, and then the compiler doesn't use any of it.
			return new IncludedContent() { IsUnsupported = exception is NotSupportedException };
		}

		return content;
	}

	/// <summary>
	/// Represents what identifies an include in an included file.
	/// </summary>
	/// <param name="File">The full path of the file.</param>
	/// <param name="Index">The number of includes in front of it in the file.</param>
	/// <param name="ProjectFolder">
	/// The folder of the project that needs it, because the compiler also looks there for the file that the include names.
	/// </param>
	internal readonly record struct Key(string File, int Index, string? ProjectFolder);

	/// <summary>
	/// Represents an include that is being followed.
	/// </summary>
	/// <param name="Element">The element.</param>
	/// <param name="File">The full path of the file that it is in.</param>
	/// <param name="Depth">The number of elements that it is in, including itself, counted from what another include selects.</param>
	private readonly record struct NestedInclude(XElement Element, string File, int Depth);

	/// <summary>
	/// Represents what an include selects, without what other includes in it stand for.
	/// </summary>
	private sealed class IncludedContent
	{
		/// <summary>
		/// Gets the includes in the selected elements.
		/// </summary>
		/// <value>The includes in their order.</value>
		public List<NestedInclude> Includes { get; } = [];

		/// <summary>
		/// Gets or sets a value that indicates whether the include is being followed, so that it leads back to itself if it is needed.
		/// </summary>
		/// <value><see langword="true"/> if it is; otherwise, <see langword="false"/>.</value>
		public bool IsInProgress { get; set; }

		/// <summary>
		/// Gets a value that indicates whether evaluating the path throws an exception that the compiler doesn't catch.
		/// </summary>
		/// <value><see langword="true"/> if it does; otherwise, <see langword="false"/>.</value>
		public bool IsUnsupported { get; init; }

		/// <summary>
		/// Gets or sets the largest number of elements that are inside each other.
		/// </summary>
		/// <value>The number, which is zero if nothing is selected.</value>
		public int Nesting { get; set; }

		/// <summary>
		/// Gets or sets the size of the selected elements.
		/// </summary>
		/// <value>The size in the way that <see cref="DocumentationInheritance.Measure"/> counts it.</value>
		public long Size { get; set; }
	}
}
