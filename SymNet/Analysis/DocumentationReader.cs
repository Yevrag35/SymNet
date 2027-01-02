using System.Xml.Linq;
using SymNet.Buffers;

namespace SymNet.Analysis;

/// <summary>
/// Provides the conversion of the XML that the compiler creates from a documentation comment to sections of plain text.
/// </summary>
/// <remarks>
/// It only knows the XML and the type that the comment belongs to. What a cref refers to has to be an annotation of its
/// attribute, as a <see cref="CrefTarget"/>. Without one, the name comes from the documentation ID, which doesn't have the names
/// of type parameters: <c>Map&lt;TKey, TValue&gt;</c> becomes <c>Map&lt;,&gt;</c>. Where an include is that failed has to be an
/// annotation too, as a <see cref="WrittenElement"/>. Everything that stands for inherited documentation has to be replaced
/// already.
/// </remarks>
internal struct DocumentationReader
{
	/// <summary>
	/// The number of characters that fit on the stack, which is enough for most sections.
	/// </summary>
	private const int STACK_LENGTH = 256;

	private readonly string _declaringTypeId;
	private string? _example;
	private List<ExceptionDocumentation>? _exceptions;
	private List<DocumentationElement>? _other;
	private OrderedDictionary<string, string>? _parameters;
	private List<string>? _problems;
	private string? _remarks;
	private Dictionary<(string Element, string? Name), List<string>>? _repeated;
	private string? _returns;
	private string? _safety;
	private List<string>? _seeAlso;
	private string? _summary;
	private OrderedDictionary<string, string>? _typeParameters;
	private string? _value;

	/// <summary>
	/// Initializes a new <see cref="DocumentationReader"/> instance for one comment.
	/// </summary>
	/// <param name="declaringTypeId">The documentation ID of the type that the comment belongs to.</param>
	private DocumentationReader(string declaringTypeId)
	{
		_declaringTypeId = declaringTypeId;
	}

	/// <summary>
	/// Appends text with a single space in place of each sequence of whitespace, and with none at the start of a line.
	/// </summary>
	/// <param name="text">The text to append to.</param>
	/// <param name="value">The characters to append.</param>
	/// <param name="start">
	/// The position in <paramref name="text"/> where the current content starts, or a negative number to keep a space there.
	/// </param>
	public static void AppendCollapsed(ref SpanStringBuilder text, scoped ReadOnlySpan<char> value, int start)
	{
		while (true)
		{
			int end = value.IndexOfAny(' ', '\n', '\t');
			if (end < 0)
			{
				text.Append(value);

				return;
			}

			text.Append(value[..end]);
			if (text.Length > start && text.AsSpan() is not [.., ' ' or '\n'])
			{
				text.Append(' ');
			}

			value = value[end..];
			int next = value.IndexOfAnyExcept(' ', '\n', '\t');
			if (next < 0)
			{
				return;
			}

			value = value[next..];
		}
	}

	/// <summary>
	/// Gets the name of the type of an exception.
	/// </summary>
	/// <param name="target">The type, or <see langword="null"/> if only its ID is known.</param>
	/// <param name="cref">The value of the attribute that refers to the type, which only matters without the type itself.</param>
	/// <returns>The name with its namespace, or the cref as it is written if it doesn't refer to anything.</returns>
	public static string GetExceptionType(CrefTarget? target, string cref)
	{
		return target?.FullName ?? (cref is [_, ':', _, ..] ? cref[2..] : cref);
	}

	/// <summary>
	/// Determines whether an element has anything in it that could become text.
	/// </summary>
	/// <param name="element">The element.</param>
	/// <returns>
	/// <see langword="false"/> if it is empty or only has whitespace; otherwise, <see langword="true"/>.
	/// </returns>
	public static bool HasContent(XElement element)
	{
		return element.HasElements || !string.IsNullOrWhiteSpace(element.Value);
	}

	/// <summary>
	/// Determines whether the compiler ignores a comment because its XML is malformed.
	/// </summary>
	/// <param name="xml">What the compiler created from the comment, which isn't empty.</param>
	/// <returns><see langword="true"/> if it does; otherwise, <see langword="false"/>.</returns>
	public static bool IsIgnored(string xml)
	{
		// All that the compiler returns for a malformed comment is an XML comment with a message, which can be translated.
		return !xml.StartsWith("<member", StringComparison.Ordinal);
	}

	/// <summary>
	/// Determines whether an element is a part of a text, and not a section of a comment.
	/// </summary>
	/// <param name="name">The name of the element.</param>
	/// <returns><see langword="true"/> if it is a part of a text; otherwise, <see langword="false"/>.</returns>
	public static bool IsPartOfText(string name)
	{
		return name is "a" or "b" or "br" or "c" or "code" or "em" or "i" or "list" or "para" or "paramref" or "see" or "strong"
			or "typeparamref" or "u";
	}

	/// <summary>
	/// Gets the elements of a comment.
	/// </summary>
	/// <param name="xml">What the compiler created from the comment, which isn't empty.</param>
	/// <returns>
	/// The element that contains the comment, or <see langword="null"/> if the compiler ignores the comment because its XML is
	/// malformed.
	/// </returns>
	public static XElement? Parse(string xml)
	{
		// Without the whitespace, two elements with only a space between them would become one word.
		return IsIgnored(xml) ? null : XElement.Parse(xml, LoadOptions.PreserveWhitespace);
	}

	/// <summary>
	/// Reads the documentation of a symbol.
	/// </summary>
	/// <param name="comment">The element that contains the comment.</param>
	/// <param name="declaringTypeId">
	/// The documentation ID of the type that declares the symbol, or of the symbol itself if it is a type. References to members
	/// of this type don't repeat its name.
	/// </param>
	/// <param name="problems">
	/// The list to add a description of each include to that the compiler left in the XML. It is created for the first one.
	/// </param>
	/// <returns>The content of the comment, or <see langword="null"/> if there is none.</returns>
	public static DocumentationSections? Read(XElement comment, string declaringTypeId, ref List<string>? problems)
	{
		DocumentationReader reader = new(declaringTypeId) { _problems = problems };
		DocumentationSections? sections = reader.Read(comment);
		problems = reader._problems;

		return sections;
	}

	/// <summary>
	/// Appends the content of a code element as a fenced block that keeps its lines, without their common indentation.
	/// </summary>
	/// <param name="text">The text to append to.</param>
	/// <param name="content">The content, as it is in the XML.</param>
	/// <param name="place">Where the element is.</param>
	private static void AppendCodeBlock(ref SpanStringBuilder text, scoped ReadOnlySpan<char> content, Place place)
	{
		content = content.TrimEnd();
		if (content.IsEmpty)
		{
			return;
		}

		// A first line on the line of the tag has no indentation that could be compared with that of the others.
		int first = content.IndexOfAnyExcept(' ', '\n', '\t');
		int lineStart = content[..first].LastIndexOf('\n') + 1;
		bool isOnTagLine = lineStart == 0;
		content = content[(isOnTagLine ? first : lineStart)..];
		int indentation = GetCommonIndentation(content, skipFirst: isOnTagLine);
		int fence = GetFenceLength(content, 3);

		BreakLine(ref text, place);
		AppendRepeated(ref text, '`', fence);
		bool isFirst = true;
		foreach (Range range in content.Split('\n'))
		{
			ReadOnlySpan<char> line = content[range];
			text.Append('\n');
			if (!line.IsWhiteSpace())
			{
				AppendRepeated(ref text, ' ', place.Indent);
				text.Append(isFirst && isOnTagLine ? line : line[indentation..]);
			}

			isFirst = false;
		}

		text.Append('\n');
		AppendRepeated(ref text, ' ', place.Indent);
		AppendRepeated(ref text, '`', fence);
		BreakLine(ref text, place);
	}

	/// <summary>
	/// Appends a name from a documentation ID, with empty type parameter brackets in place of the number of type parameters.
	/// </summary>
	/// <param name="text">The text to append to.</param>
	/// <param name="name">The name of a single type or member, such as <c>List`1</c> or <c>Cast``1</c>.</param>
	private static void AppendGenericName(ref SpanStringBuilder text, scoped ReadOnlySpan<char> name)
	{
		int end = name.IndexOf('`');

		// A cref can be written as an ID, so the number can be anything. Nothing real has more than 255 type parameters.
		if (end < 0
			|| !byte.TryParse(name[end..].TrimStart('`'), NumberStyles.None, CultureInfo.InvariantCulture, out byte count)
			|| count == 0)
		{
			text.Append(name);

			return;
		}

		text.Append(name[..end]);
		text.Append('<');
		AppendRepeated(ref text, ',', count - 1);
		text.Append('>');
	}

	/// <summary>
	/// Appends the marker in front of an item of a list.
	/// </summary>
	/// <param name="text">The text to append to.</param>
	/// <param name="number">The number of the item, or zero if the list isn't numbered.</param>
	private static void AppendMarker(ref SpanStringBuilder text, int number)
	{
		if (number == 0)
		{
			text.Append("- ");

			return;
		}

		Span<char> digits = stackalloc char[10];
		_ = number.TryFormat(digits, out int length, provider: CultureInfo.InvariantCulture);
		text.Append(digits[..length]);
		text.Append(". ");
	}

	/// <summary>
	/// Appends the same character several times.
	/// </summary>
	/// <param name="text">The text to append to.</param>
	/// <param name="value">The character.</param>
	/// <param name="count">The number of times to append it.</param>
	private static void AppendRepeated(ref SpanStringBuilder text, char value, int count)
	{
		for (int i = 0; i < count; i++)
		{
			text.Append(value);
		}
	}

	/// <summary>
	/// Ends the current line, unless nothing is on it yet.
	/// </summary>
	/// <param name="text">The text to append to.</param>
	/// <param name="place">Where the next line belongs.</param>
	private static void BreakLine(ref SpanStringBuilder text, Place place)
	{
		if (text.Length <= place.Start)
		{
			return;
		}

		// The spaces at the end can be the indentation from an earlier call, which can be different from the one for this place.
		ReadOnlySpan<char> written = text.AsSpan()[place.Start..].TrimEnd(' ');
		bool isEnded = written is [] or [.., '\n'];
		text.Truncate(place.Start + written.Length);
		if (!isEnded)
		{
			text.Append('\n');
		}

		AppendRepeated(ref text, ' ', place.Indent);
	}

	/// <summary>
	/// Gets the number of whitespace characters that every line starts with. They have to be the same ones.
	/// </summary>
	/// <param name="content">The lines. Those without any other characters don't count.</param>
	/// <param name="skipFirst">Whether the first line doesn't count either.</param>
	/// <returns>The number of characters.</returns>
	private static int GetCommonIndentation(ReadOnlySpan<char> content, bool skipFirst)
	{
		ReadOnlySpan<char> common = default;
		bool isKnown = false;
		foreach (Range range in content.Split('\n'))
		{
			ReadOnlySpan<char> line = content[range];
			if (skipFirst)
			{
				skipFirst = false;
			}
			else if (!line.IsWhiteSpace())
			{
				ReadOnlySpan<char> indentation = line[..line.IndexOfAnyExcept(' ', '\t')];
				common = isKnown ? common[..common.CommonPrefixLength(indentation)] : indentation;
				isKnown = true;
			}
		}

		return common.Length;
	}

	/// <summary>
	/// Gets the number of backticks that have to be around code so that none in the code can end it.
	/// </summary>
	/// <param name="code">The code.</param>
	/// <param name="minimum">The number that is enough for code without backticks.</param>
	/// <returns>The number of backticks.</returns>
	private static int GetFenceLength(ReadOnlySpan<char> code, int minimum)
	{
		int fence = minimum;
		for (int start = code.IndexOf('`'); start >= 0; start = code.IndexOf('`'))
		{
			code = code[start..];
			int length = code.IndexOfAnyExcept('`');
			if (length < 0)
			{
				length = code.Length;
			}

			fence = Math.Max(fence, length + 1);
			code = code[length..];
		}

		return fence;
	}

	/// <summary>
	/// Gets the value of an attribute of an element that has no field of its own.
	/// </summary>
	/// <param name="attribute">The attribute.</param>
	/// <returns>
	/// The value. If it refers to something that the answer lists, or to something ambiguous, this is the name of that and not the
	/// ID that the compiler chose.
	/// </returns>
	private static string GetAttributeText(XAttribute attribute)
	{
		return attribute.Annotation<CrefTarget>() is CrefTarget target && (target.IsListed || target.IsAmbiguous)
			? target.Name
			: attribute.Value;
	}

	/// <summary>
	/// Creates a string from a text, and removes all characters from it.
	/// </summary>
	/// <param name="text">The text.</param>
	/// <returns>The string without whitespace at the end, or <see langword="null"/> if nothing is left.</returns>
	private static string? Take(ref SpanStringBuilder text)
	{
		TrimEnd(ref text, 0);
		string? result = text.Length == 0 ? null : text.ToString();
		text.Clear();

		return result;
	}

	/// <summary>
	/// Removes spaces and line breaks from the end of a text.
	/// </summary>
	/// <param name="text">The text.</param>
	/// <param name="start">The number of characters that stay in any case.</param>
	private static void TrimEnd(ref SpanStringBuilder text, int start)
	{
		if (text.Length > start)
		{
			text.Truncate(start + text.AsSpan()[start..].TrimEnd(" \n").Length);
		}
	}

	/// <summary>
	/// Adds the text of an element that an answer has only once.
	/// </summary>
	/// <param name="known">The text of the element so far, which is set for the first one.</param>
	/// <param name="element">The name of the element.</param>
	/// <param name="name">What the element describes, or <see langword="null"/> if all of them with the same name are one.</param>
	/// <param name="content">The text, if the element has any.</param>
	private void Add(ref string? known, string element, string? name, string? content)
	{
		if (known is null)
		{
			known = content;
		}
		else if (content is not null)
		{
			// Adding each text to those in front of it would copy all of them again every time.
			_repeated ??= [];
			ref List<string>? texts = ref CollectionsMarshal.GetValueRefOrAddDefault(_repeated, (element, name), out _);
			texts ??= [known];
			texts.Add(content);
		}
	}

	/// <summary>
	/// Adds the description of a parameter or a type parameter.
	/// </summary>
	/// <param name="descriptions">The descriptions so far, which are created for the first one.</param>
	/// <param name="element">The name of the element.</param>
	/// <param name="name">The name of the parameter.</param>
	/// <param name="description">The description, if the element has one.</param>
	private void Add(ref OrderedDictionary<string, string>? descriptions, string element, string name, string? description)
	{
		if (description is not null)
		{
			descriptions ??= new OrderedDictionary<string, string>(StringComparer.Ordinal);
			string? known = descriptions.GetValueOrDefault(name);
			this.Add(ref known, element, name, description);
			descriptions[name] = known!;
		}
	}

	/// <summary>
	/// Adds the problem that the compiler couldn't replace an include by the documentation that it refers to.
	/// </summary>
	/// <param name="include">The element, which is only still there in this case.</param>
	private void AddFailedInclude(XElement include)
	{
		string place = include.Annotation<WrittenElement>()?.Place is string known ? $" in {known}" : "";
		string problem = include.Attribute("file")?.Value is string file && include.Attribute("path")?.Value is string path
			? $"The documentation at '{path}' in the file '{file}' couldn't be included{place}. Either the file doesn't exist, can't be "
				+ "read, or isn't well-formed XML, or the path can't be evaluated or matches nothing in it, or what it stands for is too "
				+ "large or has too many elements inside each other."
			: $"An include{place} was ignored because it doesn't have both a file and a path.";

		// Every element that inherits from a comment with such an include brings a copy of it.
		_problems ??= [];
		if (!_problems.Contains(problem))
		{
			_problems.Add(problem);
		}
	}

	/// <summary>
	/// Adds the text outside every element that was collected so far, if there is any.
	/// </summary>
	/// <param name="text">The collected text, which is empty afterwards.</param>
	private void AddLooseText(ref SpanStringBuilder text)
	{
		if (Take(ref text) is string content)
		{
			this.AddOther(element: null, content);
		}
	}

	/// <summary>
	/// Adds an element that has no field of its own.
	/// </summary>
	/// <param name="element">The element, or <see langword="null"/> for text outside every element.</param>
	/// <param name="content">The text of the element, if it has any.</param>
	private void AddOther(XElement? element, string? content)
	{
		OrderedDictionary<string, string>? attributes = null;
		for (XAttribute? attribute = element?.FirstAttribute; attribute is not null; attribute = attribute.NextAttribute)
		{
			attributes ??= new OrderedDictionary<string, string>(StringComparer.Ordinal);
			attributes[attribute.Name.LocalName] = GetAttributeText(attribute);
		}

		_other ??= [];
		_other.Add(new DocumentationElement(element?.Name.LocalName, attributes, content));
	}

	/// <summary>
	/// Appends everything in an element.
	/// </summary>
	/// <param name="text">The text to append to.</param>
	/// <param name="code">The empty builder for code.</param>
	/// <param name="element">The element.</param>
	/// <param name="place">Where the content of the element belongs.</param>
	private void AppendContent(ref SpanStringBuilder text, ref SpanStringBuilder code, XElement element, Place place)
	{
		// An element with only text keeps it as a string. Asking for its nodes would create one, and most elements are like this.
		if (!element.HasElements)
		{
			AppendCollapsed(ref text, element.Value, place.Start);

			return;
		}

		for (XNode? node = element.FirstNode; node is not null; node = node.NextNode)
		{
			this.AppendNode(ref text, ref code, node, place);
		}
	}

	/// <summary>
	/// Appends the content of an element, or what the element refers to if it is empty.
	/// </summary>
	/// <param name="text">The text to append to.</param>
	/// <param name="code">The empty builder for code.</param>
	/// <param name="element">The element, which can be a reference or only formatting.</param>
	/// <param name="place">Where the element is.</param>
	private void AppendInline(ref SpanStringBuilder text, ref SpanStringBuilder code, XElement element, Place place)
	{
		if (!HasContent(element))
		{
			this.AppendReference(ref text, element);

			return;
		}

		this.AppendContent(ref text, ref code, element, place);
		if (element.Attribute("href")?.Value is string address)
		{
			TrimEnd(ref text, place.Start);
			if (!text.AsSpan().EndsWith(address, StringComparison.Ordinal))
			{
				text.Append(" (");
				text.Append(address);
				text.Append(')');
			}
		}
	}

	/// <summary>
	/// Appends the content of an element as inline code.
	/// </summary>
	/// <param name="text">The text to append to.</param>
	/// <param name="code">The empty builder for code.</param>
	/// <param name="element">The element.</param>
	/// <param name="place">Where the element is.</param>
	private void AppendInlineCode(ref SpanStringBuilder text, ref SpanStringBuilder code, XElement element, Place place)
	{
		int start = text.Length;
		int contentStart = start + 1;
		text.Append('`');
		this.AppendContent(ref text, ref code, element, place with { Start = contentStart });
		TrimEnd(ref text, contentStart);
		if (text.Length == contentStart)
		{
			text.Truncate(start);

			return;
		}

		int fence = GetFenceLength(text.AsSpan()[contentStart..], 1);
		if (fence == 1)
		{
			text.Append('`');

			return;
		}

		// Code with backticks needs more of them around it, and a space if it starts or ends with one.
		code.Append(text.AsSpan()[contentStart..]);
		bool needsSpace = code.AsSpan() is ['`', ..] or [.., '`'];
		text.Truncate(start);
		AppendRepeated(ref text, '`', fence);
		AppendRepeated(ref text, ' ', needsSpace ? 1 : 0);
		text.Append(code.AsSpan());
		AppendRepeated(ref text, ' ', needsSpace ? 1 : 0);
		AppendRepeated(ref text, '`', fence);
		code.Clear();
	}

	/// <summary>
	/// Appends the content of an item or the header of a list.
	/// </summary>
	/// <param name="text">The text to append to.</param>
	/// <param name="code">The empty builder for code.</param>
	/// <param name="item">The element of the item, which can have terms and descriptions, or just text.</param>
	/// <param name="place">Where the content of the item belongs.</param>
	private void AppendItem(ref SpanStringBuilder text, ref SpanStringBuilder code, XElement item, Place place)
	{
		for (XNode? node = item.FirstNode; node is not null; node = node.NextNode)
		{
			if (node is not XElement { Name.LocalName: "term" or "description" } part)
			{
				this.AppendNode(ref text, ref code, node, place);

				continue;
			}

			TrimEnd(ref text, place.Start);
			int end = text.Length;
			if (end > place.Start)
			{
				text.Append(": ");
			}

			int partStart = text.Length;
			this.AppendContent(ref text, ref code, part, place with { Start = partStart });
			if (text.Length == partStart)
			{
				text.Truncate(end);
			}
		}
	}

	/// <summary>
	/// Appends a list, with one line for each item.
	/// </summary>
	/// <param name="text">The text to append to.</param>
	/// <param name="code">The empty builder for code.</param>
	/// <param name="list">The element of the list.</param>
	/// <param name="place">Where the list is.</param>
	private void AppendList(ref SpanStringBuilder text, ref SpanStringBuilder code, XElement list, Place place)
	{
		bool isNumbered = list.Attribute("type")?.Value == "number";
		int number = 0;
		BreakLine(ref text, place);
		for (XNode? node = list.FirstNode; node is not null; node = node.NextNode)
		{
			if (node is not XElement { Name.LocalName: "item" or "listheader" } item)
			{
				this.AppendNode(ref text, ref code, node, place);

				continue;
			}

			BreakLine(ref text, place);
			int lineStart = text.Length;
			if (item.Name.LocalName == "item")
			{
				AppendMarker(ref text, isNumbered ? ++number : 0);
			}

			// The further lines of an item are below its content and not below its marker.
			int contentStart = text.Length;
			this.AppendItem(ref text, ref code, item, new Place(contentStart, place.Indent + contentStart - lineStart));
			TrimEnd(ref text, contentStart);
			if (text.Length == contentStart)
			{
				text.Truncate(lineStart);
			}
		}

		BreakLine(ref text, place);
	}

	/// <summary>
	/// Appends the short name from a documentation ID, for a cref that doesn't have a <see cref="CrefTarget"/>.
	/// </summary>
	/// <param name="text">The text to append to.</param>
	/// <param name="id">The documentation ID that the compiler put in place of the cref.</param>
	private readonly void AppendName(ref SpanStringBuilder text, string id)
	{
		// After !: is the text of a cref that the compiler can't resolve.
		if (id is not [char kind, ':', ..] || kind is '!' or 'N')
		{
			text.Append(id.AsSpan(id is ['!' or 'N', ':', ..] ? 2 : 0));

			return;
		}

		ReadOnlySpan<char> name = id.AsSpan(2);
		if (kind == 'T')
		{
			AppendGenericName(ref text, name[(name.LastIndexOf('.') + 1)..]);

			return;
		}

		int parameters = name.IndexOf('(');
		if (parameters >= 0)
		{
			name = name[..parameters];
		}

		int end = name.LastIndexOf('.');
		ReadOnlySpan<char> member = name[(end + 1)..];
		ReadOnlySpan<char> type = name[..Math.Max(end, 0)];
		ReadOnlySpan<char> typeName = type[(type.LastIndexOf('.') + 1)..];

		// The ID of an extension member also has the type that the compiler creates for its block, which has no name in source.
		if (typeName is ['<', ..])
		{
			type = type[..Math.Max(type.Length - typeName.Length - 1, 0)];
			typeName = type[(type.LastIndexOf('.') + 1)..];
		}

		// The name of the type alone would mean the type, so a constructor always has both.
		bool isConstructor = member is "#ctor";
		if (!typeName.IsEmpty && (isConstructor || !type.SequenceEqual(_declaringTypeId.AsSpan(2))))
		{
			AppendGenericName(ref text, typeName);
			text.Append('.');
		}

		if (isConstructor)
		{
			int arity = typeName.IndexOf('`');
			text.Append(arity < 0 ? typeName : typeName[..arity]);
		}
		else if (kind == 'P' && parameters >= 0)
		{
			text.Append("this[]");
		}
		else
		{
			AppendGenericName(ref text, member);
		}
	}

	/// <summary>
	/// Appends a node of a text in the form that it has in the result.
	/// </summary>
	/// <param name="text">The text to append to.</param>
	/// <param name="code">The empty builder for code.</param>
	/// <param name="node">The node. Nothing is appended for an XML comment.</param>
	/// <param name="place">Where the node is.</param>
	private void AppendNode(ref SpanStringBuilder text, ref SpanStringBuilder code, XNode node, Place place)
	{
		if (node is XText characters)
		{
			AppendCollapsed(ref text, characters.Value, place.Start);

			return;
		}

		if (node is not XElement element)
		{
			return;
		}

		switch (element.Name.LocalName)
		{
			case "br":
				BreakLine(ref text, place);
				break;

			case "c":
				this.AppendInlineCode(ref text, ref code, element, place);
				break;

			case "code" when element.FirstNode is XText { NextNode: null } only:
				AppendCodeBlock(ref text, only.Value, place);
				break;

			case "code":
				this.AppendUnformatted(ref code, element);
				AppendCodeBlock(ref text, code.AsSpan(), place);
				code.Clear();
				break;

			case "list":
				this.AppendList(ref text, ref code, element, place);
				break;

			case "para":
				BreakLine(ref text, place);
				this.AppendContent(ref text, ref code, element, place);
				BreakLine(ref text, place);
				break;

			case "include":
				this.AddFailedInclude(element);
				this.AppendContent(ref text, ref code, element, place);
				break;

			default:
				this.AppendInline(ref text, ref code, element, place);
				break;
		}
	}

	/// <summary>
	/// Appends what an element without content refers to.
	/// </summary>
	/// <param name="text">The text to append to.</param>
	/// <param name="element">The element. Nothing is appended if it isn't a reference.</param>
	private readonly void AppendReference(ref SpanStringBuilder text, XElement element)
	{
		if (element.Attribute("cref") is XAttribute cref)
		{
			if (cref.Annotation<CrefTarget>() is CrefTarget target)
			{
				text.Append(target.Name);
			}
			else
			{
				this.AppendName(ref text, cref.Value);
			}

			return;
		}

		string name = element.Name.LocalName is "paramref" or "typeparamref" ? "name" : "langword";
		text.Append((element.Attribute(name) ?? element.Attribute("href"))?.Value);
	}

	/// <summary>
	/// Appends the content of an element without changing its whitespace or adding any formatting.
	/// </summary>
	/// <param name="code">The text to append to.</param>
	/// <param name="element">The element.</param>
	private void AppendUnformatted(ref SpanStringBuilder code, XElement element)
	{
		for (XNode? node = element.FirstNode; node is not null; node = node.NextNode)
		{
			if (node is XText characters)
			{
				code.Append(characters.Value);
			}
			else if (node is XElement child)
			{
				if (child.Name.LocalName == "include")
				{
					this.AddFailedInclude(child);
				}

				if (HasContent(child))
				{
					this.AppendUnformatted(ref code, child);
				}
				else
				{
					this.AppendReference(ref code, child);
				}
			}
		}
	}

	/// <summary>
	/// Joins the texts of each element that the comment has several times, with an empty line between them.
	/// </summary>
	private void JoinRepeated()
	{
		if (_repeated is null)
		{
			return;
		}

		foreach (((string element, string? name), List<string> texts) in _repeated)
		{
			string text = string.Join("\n\n", texts);
			switch (element)
			{
				case "summary":
					_summary = text;
					break;

				case "remarks":
					_remarks = text;
					break;

				case "returns":
					_returns = text;
					break;

				case "value":
					_value = text;
					break;

				case "safety":
					_safety = text;
					break;

				case "example":
					_example = text;
					break;

				case "param":
					_parameters![name!] = text;
					break;

				default:
					_typeParameters![name!] = text;
					break;
			}
		}
	}

	/// <summary>
	/// Reads the whole comment.
	/// </summary>
	/// <param name="member">The element that contains the comment.</param>
	/// <returns>The content, or <see langword="null"/> if there is none.</returns>
	private DocumentationSections? Read(XElement member)
	{
		// The second builder is only for code that has other elements or backticks in it. Both have a buffer on the stack, because
		// the compiler doesn't accept one with and one without it in the same call.
		SpanStringBuilder text = new(stackalloc char[STACK_LENGTH]);
		SpanStringBuilder code = new(stackalloc char[STACK_LENGTH]);
		try
		{
			for (XNode? node = member.FirstNode; node is not null; node = node.NextNode)
			{
				if (node is XElement section && !IsPartOfText(section.Name.LocalName))
				{
					this.AddLooseText(ref text);
					this.ReadSection(ref text, ref code, section);
				}
				else
				{
					this.AppendNode(ref text, ref code, node, default);
				}
			}

			this.AddLooseText(ref text);
		}
		finally
		{
			code.Dispose();
			text.Dispose();
		}

		this.JoinRepeated();
		bool isEmpty = (_summary ?? _remarks ?? _returns ?? _value ?? _safety ?? _example) is null
			&& _typeParameters is null
			&& _parameters is null
			&& _exceptions is null
			&& _seeAlso is null
			&& _other is null;

		return isEmpty ? null : new DocumentationSections(
			_summary,
			_remarks,
			_typeParameters,
			_parameters,
			_returns,
			_value,
			_exceptions,
			_safety,
			_example,
			_seeAlso,
			_other);
	}

	/// <summary>
	/// Reads one of the elements that a comment consists of.
	/// </summary>
	/// <param name="text">The empty builder for the text of the section.</param>
	/// <param name="code">The empty builder for code.</param>
	/// <param name="section">The element.</param>
	private void ReadSection(ref SpanStringBuilder text, ref SpanStringBuilder code, XElement section)
	{
		string element = section.Name.LocalName;
		if (element == "include")
		{
			this.AddFailedInclude(section);

			return;
		}

		if (element == "seealso")
		{
			this.AppendInline(ref text, ref code, section, default);
			if (Take(ref text) is string related)
			{
				_seeAlso ??= [];
				_seeAlso.Add(related);
			}

			return;
		}

		this.AppendContent(ref text, ref code, section, default);
		string? content = Take(ref text);
		switch (element)
		{
			case "summary":
				this.Add(ref _summary, element, name: null, content);
				break;

			case "remarks":
				this.Add(ref _remarks, element, name: null, content);
				break;

			case "returns":
				this.Add(ref _returns, element, name: null, content);
				break;

			case "value":
				this.Add(ref _value, element, name: null, content);
				break;

			case "safety":
				this.Add(ref _safety, element, name: null, content);
				break;

			case "example":
				this.Add(ref _example, element, name: null, content);
				break;

			case "param" when section.Attribute("name")?.Value is string name:
				this.Add(ref _parameters, element, name, content);
				break;

			case "typeparam" when section.Attribute("name")?.Value is string name:
				this.Add(ref _typeParameters, element, name, content);
				break;

			case "exception" when section.Attribute("cref") is XAttribute cref:
				_exceptions ??= [];
				_exceptions.Add(new ExceptionDocumentation(GetExceptionType(cref.Annotation<CrefTarget>(), cref.Value), content));
				break;

			default:
				this.AddOther(section, content);
				break;
		}
	}

	/// <summary>
	/// Represents where something belongs in a text.
	/// </summary>
	/// <param name="Start">
	/// The position where the content around it starts, such as the one after the marker of an item. There is no line to end and
	/// no space to add before anything else is written after this position.
	/// </param>
	/// <param name="Indent">The number of spaces that each further line starts with.</param>
	private readonly record struct Place(int Start, int Indent);
}
