using System.Xml.Linq;
using Microsoft.CodeAnalysis;

namespace SymNet.Analysis;

/// <summary>
/// Provides the compiler with the files that the documentation comments of a project include.
/// </summary>
/// <remarks>
/// Roslyn's own resolver looks for each file first in the folder of the file that includes it, and then in that of the project.
/// This one does the same, but everything that it finds out about a file comes from <see cref="IncludedFiles"/>, and not from
/// what is on disk at the moment.
/// </remarks>
internal sealed class SnapshotXmlResolver : XmlFileResolver
{
	private readonly IncludedFiles _files;
	private readonly bool _keepsCrefs;

	/// <summary>
	/// Gets the name of the attribute that has a cref as it is written in an included file.
	/// </summary>
	/// <value>The name, which is in a namespace of its own, so that no other attribute has it.</value>
	public static XName WrittenCref { get; } = XName.Get("cref", "urn:symnet");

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

		using MemoryStream result = new(content.Length);
		document.Save(result, SaveOptions.DisableFormatting);

		return result.ToArray();
	}
}
