using System.Collections.Concurrent;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;

namespace SymNet.Analysis;

/// <summary>
/// Represents the XML files that the documentation comments of a loaded solution include.
/// </summary>
/// <remarks>
/// <para>
/// The compiler opens an included file again for each comment that needs it, and only when something asks for that comment. An
/// instance reads each file once and keeps what it found, so every project and every query gets the same version. That a file
/// doesn't exist or can't be used is kept too. Otherwise, one member could have documentation that another one is missing.
/// </para>
/// <para>
/// Reading is safe from several threads at once. Those that need the same file wait for the first one to read it.
/// </para>
/// </remarks>
internal sealed class IncludedFiles
{
	// Like the compiler, except for the comments. It puts one in place of an include that it can't expand, and nothing else
	// would tell that from a comment in the file.
	private static readonly XmlReaderSettings s_settings = new() { DtdProcessing = DtdProcessing.Prohibit, IgnoreComments = true };

	private readonly ConcurrentDictionary<string, Lazy<byte[]?>> _contents = new(SnapshotFiles.PathComparer);

	// A file with many includes is needed again for each of them, but only until the compiler got to all of them. This is also
	// the lock for following includes, because the same document can't be used by several threads.
	private readonly Dictionary<string, WeakReference<XDocument>> _documents = [];
	private readonly ConcurrentDictionary<NestedIncludes.Key, bool> _mustLeave = [];
	private SnapshotFiles? _snapshotFiles;

	/// <summary>
	/// Makes the compiler get the included files of every project from this instance.
	/// </summary>
	/// <remarks>
	/// Call this before anything needs a compilation, and <see cref="TrackIn"/> after it.
	/// </remarks>
	/// <param name="solution">The solution, as Roslyn loaded it.</param>
	/// <returns>The solution to use.</returns>
	public Solution Attach(Solution solution)
	{
		Solution result = solution;
		foreach (Project project in solution.Projects)
		{
			if (project.CompilationOptions is CompilationOptions options)
			{
				string? folder = (options.XmlReferenceResolver as XmlFileResolver)?.BaseDirectory ?? Path.GetDirectoryName(project.FilePath);
				result = result.WithProjectCompilationOptions(
					project.Id,
					options.WithXmlReferenceResolver(new SnapshotXmlResolver(folder, this)));
			}
		}

		return result;
	}

	/// <summary>
	/// Gets the content that a file had when it was first needed.
	/// </summary>
	/// <param name="path">The full path of the file.</param>
	/// <returns>
	/// The XML, which is empty if the file exists but can't be read, isn't well-formed, or has more elements inside each other than
	/// <see cref="DocumentationLimits.MAX_INCLUDED_NESTING"/>, or <see langword="null"/> if the file doesn't exist. Each include in it
	/// has its number (see <see cref="SnapshotXmlResolver.NumberIncludes"/>). Every call returns the same array, which nobody may
	/// change.
	/// </returns>
	public byte[]? GetContent(string path)
	{
		// Two threads can create an entry for the same file, but both use the one that is added, and only that one reads the file.
		return _contents.GetOrAdd(
			Path.GetFullPath(path),
			static (fullPath, files) => new Lazy<byte[]?>(() => files.Read(fullPath)),
			this).Value;
	}

	/// <summary>
	/// Gets the XML of a file for <see cref="NestedIncludes"/>, which only one thread uses at a time.
	/// </summary>
	/// <param name="path">The full path of the file.</param>
	/// <returns>The document, which must not be changed, or <see langword="null"/> if the compiler can't use the file.</returns>
	public XDocument? GetDocument(string path)
	{
		if (_documents.TryGetValue(path, out WeakReference<XDocument>? known) && known.TryGetTarget(out XDocument? document))
		{
			return document;
		}

		if (this.GetContent(path) is not { Length: > 0 } content)
		{
			return null;
		}

		document = XDocument.Load(new MemoryStream(content, writable: false), LoadOptions.PreserveWhitespace);
		_documents[path] = new WeakReference<XDocument>(document);

		return document;
	}

	/// <summary>
	/// Determines whether the compiler has to leave an include in a file as it is, because it can't put anything in its place.
	/// </summary>
	/// <param name="include">The include.</param>
	/// <param name="resolver">The resolver of the project that needs it.</param>
	/// <returns><see langword="true"/> if it does; otherwise, <see langword="false"/>. It is always the same for an include.</returns>
	public bool MustLeave(NestedIncludes.Key include, SnapshotXmlResolver resolver)
	{
		if (_mustLeave.TryGetValue(include, out bool mustLeave))
		{
			return mustLeave;
		}

		lock (_documents)
		{
			if (!_mustLeave.ContainsKey(include))
			{
				NestedIncludes.Follow(include, resolver, this, _mustLeave);
			}
		}

		return _mustLeave[include];
	}

	/// <summary>
	/// Converts XML to the content of a file.
	/// </summary>
	/// <param name="document">The XML.</param>
	/// <param name="capacity">About how many bytes it takes.</param>
	/// <returns>The content.</returns>
	public static byte[] ToBytes(XDocument document, int capacity)
	{
		using MemoryStream result = new(capacity);
		document.Save(result, SaveOptions.DisableFormatting);

		return result.ToArray();
	}

	/// <summary>
	/// Sets what finds out whether the files have changed.
	/// </summary>
	/// <param name="snapshotFiles">The files that the solution was loaded from, which each included file is added to.</param>
	public void TrackIn(SnapshotFiles snapshotFiles)
	{
		_snapshotFiles = snapshotFiles;
	}

	/// <summary>
	/// Removes the comments from XML, and numbers the includes in it.
	/// </summary>
	/// <param name="content">The content of a file.</param>
	/// <returns>The changed XML, or an empty array if the compiler wouldn't accept it or would overflow the stack.</returns>
	private static byte[] Normalize(byte[] content)
	{
		try
		{
			using XmlReader reader = XmlReader.Create(new MemoryStream(content, writable: false), s_settings);
			XDocument document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
			if (DocumentationLimits.IsNestedDeeper(document.Root!, outer: 1, DocumentationLimits.MAX_INCLUDED_NESTING))
			{
				return [];
			}

			SnapshotXmlResolver.NumberIncludes(document);

			return ToBytes(document, content.Length);
		}
		catch (XmlException)
		{
			return [];
		}
	}

	/// <summary>
	/// Reads a file, and starts to track it.
	/// </summary>
	/// <param name="path">The full path of the file.</param>
	/// <returns>What <see cref="GetContent"/> returns for the file from now on.</returns>
	private byte[]? Read(string path)
	{
		TrackedFile file = new(path) { IsKnownInput = true };
		byte[]? content;
		try
		{
			content = file.CaptureContent();
		}
		catch (Exception exception) when (TrackedFile.IsReadError(exception))
		{
			if (!File.Exists(path))
			{
				// The file system doesn't allow the name, or can't reach the folder. No check could find out more than that.
				return null;
			}

			content = [];
		}

		// A missing file matters too, because the compiler would use it if it existed.
		_snapshotFiles!.TrackIncluded(file);

		return content is { Length: > 0 } ? Normalize(content) : content;
	}
}
