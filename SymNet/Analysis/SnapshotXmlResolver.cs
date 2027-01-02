using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using SymNet.Buffers;

namespace SymNet.Analysis;

/// <summary>
/// Provides the compiler with the files that the documentation comments of a project include.
/// </summary>
/// <remarks>
/// <para>
/// Roslyn's own resolver looks for each file first in the folder of the file that includes it, and then in that of the project.
/// This one does the same, but everything that it finds out about a file comes from <see cref="IncludedFiles"/>, and not from
/// what is on disk at the moment.
/// </para>
/// <para>
/// It also keeps the compiler from replacing more includes inside of others than it can handle. The compiler asks it about each
/// include, but only says which file the include names and which one it is in. So each include in a file has a number in front of
/// the name, which <see cref="RestoreIncludes"/> has to remove from those that are still in a comment afterwards.
/// </para>
/// </remarks>
internal sealed class SnapshotXmlResolver : XmlFileResolver
{
	/// <summary>
	/// The namespace of everything that SymNet adds to an included file.
	/// </summary>
	private const string NAMESPACE = "urn:symnet";

	/// <summary>
	/// What is in front of the number of an include.
	/// </summary>
	private const string NUMBER_PREFIX = NAMESPACE + ":";

	private readonly IncludedFiles _files;
	private readonly bool _keepsCrefs;

	/// <summary>
	/// Gets the name of the attribute that has a cref as it is written in an included file.
	/// </summary>
	/// <value>The name, which is in a namespace of its own, so that no other attribute has it.</value>
	public static XName WrittenCref { get; } = XName.Get("cref", NAMESPACE);

	/// <summary>
	/// Initializes a new <see cref="SnapshotXmlResolver"/> instance for a project.
	/// </summary>
	/// <param name="projectFolder">The full path of the project's folder, if it has one.</param>
	/// <param name="files">The included files of the solution.</param>
	/// <param name="keepsCrefs">
	/// <see langword="true"/> to add <see cref="WrittenCref"/> to each element with a cref, because the compiler replaces the cref
	/// by an ID; otherwise, <see langword="false"/>.
	/// </param>
	public SnapshotXmlResolver(string? projectFolder, IncludedFiles files, bool keepsCrefs = false)
		: base(projectFolder)
	{
		_files = files;
		_keepsCrefs = keepsCrefs;
	}

	/// <summary>
	/// Gets the file that an include in an included file names.
	/// </summary>
	/// <param name="include">The include, after <see cref="NumberIncludes"/>.</param>
	/// <param name="index">Gets the number of includes in front of it in its file, or -1 if it has no number.</param>
	/// <returns>The file as it is written, or <see langword="null"/> if the include doesn't name one.</returns>
	public static string? GetWrittenFile(XElement include, out int index)
	{
		index = -1;

		return include.Attribute("file")?.Value is string value ? GetWrittenFile(value, out index) : null;
	}

	/// <summary>
	/// Adds the number to each include in a file.
	/// </summary>
	/// <param name="document">The file.</param>
	public static void NumberIncludes(XDocument document)
	{
		int index = 0;
		foreach (XElement include in document.Descendants("include"))
		{
			if (include.Attribute("file") is XAttribute file)
			{
				file.Value = string.Create(CultureInfo.InvariantCulture, $"{NUMBER_PREFIX}{index}:{file.Value}");
			}

			index++;
		}
	}

	/// <summary>
	/// Removes the numbers from the includes that the compiler couldn't replace.
	/// </summary>
	/// <param name="xml">What the compiler created from a comment.</param>
	/// <returns>The XML with every include as it is written.</returns>
	public static string RestoreIncludes(string xml)
	{
		const string START = " file=\"" + NUMBER_PREFIX;
		int start = xml.IndexOf(START, StringComparison.Ordinal);
		if (start < 0)
		{
			return xml;
		}

		SpanStringBuilder result = new(xml.Length);
		try
		{
			int written = 0;
			while (start >= 0)
			{
				int file = start + START.Length - NUMBER_PREFIX.Length;
				result.Append(xml.AsSpan(written..file));
				written = file + GetNumberLength(xml.AsSpan(file), out _);

				// An author can have written the same text without a number, which stays.
				start = xml.IndexOf(START, file, StringComparison.Ordinal);
			}

			result.Append(xml.AsSpan(written));

			return result.ToString();
		}
		finally
		{
			result.Dispose();
		}
	}

	/// <summary>
	/// Finds the file that an include names, whether or not the compiler can replace the include.
	/// </summary>
	/// <param name="file">The file as it is written.</param>
	/// <param name="includingFile">The full path of the file that the include is in.</param>
	/// <returns>The full path of the file, or <see langword="null"/> if it doesn't exist.</returns>
	public string? FindFile(string file, string? includingFile)
	{
		return base.ResolveReference(file, includingFile);
	}

	/// <summary>
	/// Creates a resolver for the same files that also keeps each cref as it is written.
	/// </summary>
	/// <returns>The resolver, which is equal to this one.</returns>
	public SnapshotXmlResolver KeepCrefs()
	{
		return new SnapshotXmlResolver(this.BaseDirectory, _files, keepsCrefs: true);
	}

	/// <summary>
	/// Determines whether another resolver finds the same files.
	/// </summary>
	/// <remarks>
	/// Whether one of them keeps the crefs makes no difference. Roslyn compares the resolvers of two compilations to find out
	/// whether the second one can use the referenced assemblies of the first one, and those don't depend on documentation.
	/// </remarks>
	/// <param name="obj">The object to compare with.</param>
	/// <returns><see langword="true"/> if it does; otherwise, <see langword="false"/>.</returns>
	public override bool Equals(object? obj)
	{
		return base.Equals(obj) && ReferenceEquals(_files, ((SnapshotXmlResolver)obj!)._files);
	}

	/// <inheritdoc/>
	public override int GetHashCode()
	{
		return base.GetHashCode();
	}

	/// <summary>
	/// Opens the content of an included file.
	/// </summary>
	/// <param name="resolvedPath">The full path of the file.</param>
	/// <returns>A new stream, which the caller must dispose.</returns>
	/// <exception cref="IOException">Thrown when the file can't be read or isn't well-formed XML.</exception>
	public override Stream OpenRead(string resolvedPath)
	{
		if (_files.GetContent(resolvedPath) is { Length: > 0 } content)
		{
			return new MemoryStream(_keepsCrefs ? AddWrittenCrefs(content) : content, writable: false);
		}

		// This exception makes the compiler leave the include in the comment, where it can be found and reported. If it read the
		// malformed XML itself, the include would be gone, and it doesn't handle any other exception.
		throw new IOException($"The file '{resolvedPath}' can't be read or isn't well-formed XML.");
	}

	/// <summary>
	/// Finds the file that an include names, unless the include stands for more than the compiler can put in its place.
	/// </summary>
	/// <param name="path">The file as the include names it.</param>
	/// <param name="baseFilePath">The full path of the file that the include is in, which can be a source file.</param>
	/// <returns>
	/// The full path of the file, or <see langword="null"/>, which makes the compiler leave the include in the comment.
	/// </returns>
	public override string? ResolveReference(string path, string? baseFilePath)
	{
		string file = GetWrittenFile(path, out int index);

		return index >= 0
			&& baseFilePath is not null
			&& _files.IsExcessive(new NestedIncludes.Key(baseFilePath, index, this.BaseDirectory), this)
				? null
				: this.FindFile(file, baseFilePath);
	}

	/// <inheritdoc/>
	protected override bool FileExists([NotNullWhen(true)] string? resolvedPath)
	{
		return resolvedPath is not null && _files.GetContent(resolvedPath) is not null;
	}

	/// <summary>
	/// Adds the second attribute to each element with a cref.
	/// </summary>
	/// <param name="content">The content of an included file, which is well-formed.</param>
	/// <returns>The changed XML.</returns>
	private static byte[] AddWrittenCrefs(byte[] content)
	{
		XDocument document = XDocument.Load(new MemoryStream(content, writable: false), LoadOptions.PreserveWhitespace);
		foreach (XElement element in document.Descendants())
		{
			if (element.Attribute("cref") is XAttribute cref)
			{
				element.Add(new XAttribute(WrittenCref, cref.Value));
			}
		}

		return IncludedFiles.ToBytes(document, content.Length);
	}

	/// <summary>
	/// Gets the length of what <see cref="NumberIncludes"/> puts in front of the file that an include names.
	/// </summary>
	/// <param name="value">The text that can start with it.</param>
	/// <param name="index">Gets the number, or -1 if there is none.</param>
	/// <returns>The number of characters, which is zero if there is no number.</returns>
	private static int GetNumberLength(ReadOnlySpan<char> value, out int index)
	{
		if (value.StartsWith(NUMBER_PREFIX, StringComparison.Ordinal))
		{
			int length = value[NUMBER_PREFIX.Length..].IndexOf(':');
			if (length > 0
				&& int.TryParse(value.Slice(NUMBER_PREFIX.Length, length), NumberStyles.None, CultureInfo.InvariantCulture, out index))
			{
				return NUMBER_PREFIX.Length + length + 1;
			}
		}

		index = -1;

		return 0;
	}

	/// <summary>
	/// Gets the file that an include names.
	/// </summary>
	/// <param name="value">The value of the attribute, which has the number of the include in front of it if that is in a file.</param>
	/// <param name="index">Gets the number, or -1 if there is none.</param>
	/// <returns>The file as it is written.</returns>
	private static string GetWrittenFile(string value, out int index)
	{
		return value[GetNumberLength(value, out index)..];
	}
}
