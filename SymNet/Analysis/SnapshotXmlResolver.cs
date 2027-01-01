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

	/// <summary>
	/// Initializes a new <see cref="SnapshotXmlResolver"/> instance for a project.
	/// </summary>
	/// <param name="projectFolder">The full path of the project's folder, if it has one.</param>
	/// <param name="files">The included files of the solution.</param>
	public SnapshotXmlResolver(string? projectFolder, IncludedFiles files)
		: base(projectFolder)
	{
		_files = files;
	}

	/// <inheritdoc/>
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
			return new MemoryStream(content, writable: false);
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
}
