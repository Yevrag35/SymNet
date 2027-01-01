using System.Security.Cryptography;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace SymNet.Analysis;

/// <summary>
/// Represents a file that a solution was loaded from, or that would change the solution if it existed.
/// </summary>
/// <remarks>
/// <para>
/// The time of the last write and the length only show that a file needs a closer look. Builds and version control often
/// write the same content again, so a file only counts as modified when its content is different.
/// </para>
/// <para>
/// An edit that keeps both the length and the time isn't noticed. That takes a tool that sets the time back, or two writes
/// within the resolution of the file system's clock.
/// </para>
/// <para>
/// An instance isn't safe to use from several threads at once.
/// </para>
/// </remarks>
internal sealed class TrackedFile
{
	private const long MISSING = -1;
	private const long UNKNOWN = -2;

	// Reading the metadata through the same instance each time allocates nothing.
	private readonly FileInfo _info;
	private OneOrListOf<TextDocument> _documents;
	private byte[]? _hash;
	private DateTime _lastWriteTime;
	private long _length = UNKNOWN;

	/// <summary>
	/// Gets or sets a value that indicates whether the solution is known to depend on the file.
	/// </summary>
	/// <value>
	/// <see langword="true"/> if the solution was loaded from the file, or lists it without it existing; otherwise,
	/// <see langword="false"/>.
	/// </value>
	public bool IsKnownInput { get; set; }

	/// <summary>
	/// Gets or sets a value that indicates whether a change to the file has been reported.
	/// </summary>
	/// <value><see langword="true"/> if there is no need to look at the file again; otherwise, <see langword="false"/>.</value>
	public bool IsReported { get; set; }

	/// <summary>
	/// Gets a value that indicates whether the file had the same metadata as before when a check last looked.
	/// </summary>
	/// <value>
	/// <see langword="true"/> if the time and the length were the same, or the file still didn't exist; otherwise,
	/// <see langword="false"/>, which includes a file that is inaccessible.
	/// </value>
	public bool IsUnchanged { get; private set; }

	/// <summary>
	/// Gets the time of the last write that the file had when its state was remembered.
	/// </summary>
	/// <value>The time in UTC, or <see langword="null"/> if the file didn't exist or couldn't be read.</value>
	public DateTime? LastWriteTime => _length < 0 ? null : _lastWriteTime;

	/// <summary>
	/// Gets the full path of the file.
	/// </summary>
	/// <value>The full path.</value>
	public string Path => _info.FullName;

	/// <summary>
	/// Initializes a new <see cref="TrackedFile"/> instance for a path, without looking at the file.
	/// </summary>
	/// <param name="path">The full path of the file, which doesn't have to exist.</param>
	public TrackedFile(string path)
	{
		_info = new FileInfo(path);
	}

	/// <summary>
	/// Adds a document that Roslyn reads from the file.
	/// </summary>
	/// <param name="document">
	/// The document. A file has one for each project and target framework that it belongs to, and Roslyn reads it for each.
	/// </param>
	public void AddDocument(TextDocument document)
	{
		_documents = _documents.Add(document);
	}

	/// <summary>
	/// Remembers the current state of the file, to compare it with later.
	/// </summary>
	/// <remarks>
	/// If the file can't be read, later checks say that they can't compare it.
	/// </remarks>
	/// <param name="includeContent">
	/// <see langword="true"/> to also remember a hash of the content; otherwise, <see langword="false"/>. Documents don't need
	/// one, because Roslyn keeps their text. Without either, every write counts as a modification.
	/// </param>
	/// <returns>The time of the last write in UTC, or <see langword="null"/> if the file doesn't exist or can't be read.</returns>
	public DateTime? Capture(bool includeContent)
	{
		try
		{
			// The metadata comes first. If the file changes in between, its time no longer matches, and a check looks at it again.
			(_lastWriteTime, _length) = this.ReadMetadata();
			if (includeContent && _length != MISSING)
			{
				_hash = this.ComputeHash();
			}
		}
		catch (Exception exception) when (IsReadError(exception))
		{
			_length = UNKNOWN;
		}

		return this.LastWriteTime;
	}

	/// <summary>
	/// Reads the file, and remembers its current state to compare it with later.
	/// </summary>
	/// <remarks>
	/// The state is that of the returned content, whatever happens to the file in the meantime. If this throws an exception,
	/// later checks say that they can't compare the file.
	/// </remarks>
	/// <returns>The content, or <see langword="null"/> if the file doesn't exist.</returns>
	/// <exception cref="IOException">Thrown when the file can't be read.</exception>
	/// <exception cref="UnauthorizedAccessException">Thrown when access to the file is denied.</exception>
	public byte[]? CaptureContent()
	{
		_length = UNKNOWN;
		(DateTime lastWriteTime, long length) = this.ReadMetadata();
		byte[]? content = null;
		if (length != MISSING)
		{
			using FileStream stream = this.OpenRead();
			content = new byte[stream.Length];
			stream.ReadExactly(content);
			_hash = SHA256.HashData(content);
		}

		_lastWriteTime = lastWriteTime;
		_length = length;

		return content;
	}

	/// <summary>
	/// Finds out how the file has changed.
	/// </summary>
	/// <remarks>
	/// Call this when <see cref="IsUnchanged"/> is <see langword="false"/>. If the content is still the same, the
	/// file's new metadata is remembered, so that the next check doesn't read the content again.
	/// </remarks>
	/// <param name="cancellationToken">The token that cancels reading the file.</param>
	/// <returns>The kind of change, or <see langword="null"/> if the content is still the same.</returns>
	/// <exception cref="InvalidDataException">Thrown when the file is too long to be source.</exception>
	/// <exception cref="IOException">
	/// Thrown when the file can't be read now, or couldn't be read when its state should have been remembered.
	/// </exception>
	/// <exception cref="OperationCanceledException">Thrown when reading is canceled.</exception>
	/// <exception cref="UnauthorizedAccessException">Thrown when access to the file is denied.</exception>
	public async Task<FileChangeKind?> FindChangeAsync(CancellationToken cancellationToken)
	{
		(DateTime lastWriteTime, long length) = this.ReadMetadata();
		if (_length == UNKNOWN && (length == MISSING || _documents.Count == 0))
		{
			throw new IOException("It couldn't be read when it was first needed, so there is nothing to compare it with.");
		}

		if (length == MISSING)
		{
			return FileChangeKind.Deleted;
		}

		if (_length == MISSING)
		{
			return FileChangeKind.Added;
		}

		if (!await this.HasSameContentAsync(cancellationToken).ConfigureAwait(false))
		{
			return FileChangeKind.Modified;
		}

		_lastWriteTime = lastWriteTime;
		_length = length;

		return null;
	}

	/// <summary>
	/// Updates <see cref="IsUnchanged"/> from the file's current metadata.
	/// </summary>
	public void UpdateIsUnchanged()
	{
		try
		{
			this.IsUnchanged = this.ReadMetadata() == (_lastWriteTime, _length);
		}
		catch (Exception exception) when (IsReadError(exception))
		{
			this.IsUnchanged = false;
		}
	}

	/// <summary>
	/// Determines whether an exception means that a file or folder can't be read at the moment.
	/// </summary>
	/// <param name="exception">The exception.</param>
	/// <returns><see langword="true"/> if it does; otherwise, <see langword="false"/>.</returns>
	public static bool IsReadError(Exception exception)
	{
		// Roslyn throws the last one for a file that is too long to be source.
		return exception is IOException or UnauthorizedAccessException or InvalidDataException;
	}

	/// <summary>
	/// Computes a hash of the file's content.
	/// </summary>
	/// <returns>The hash.</returns>
	private byte[] ComputeHash()
	{
		using FileStream stream = this.OpenRead();

		return SHA256.HashData(stream);
	}

	/// <summary>
	/// Determines whether the file has the content that the solution was loaded with.
	/// </summary>
	/// <param name="cancellationToken">The token that cancels reading the file.</param>
	/// <returns>
	/// <see langword="true"/> if the content is the same; otherwise, <see langword="false"/>, which includes a file whose
	/// content wasn't remembered.
	/// </returns>
	private async Task<bool> HasSameContentAsync(CancellationToken cancellationToken)
	{
		if (_documents.Count == 0)
		{
			return _hash is not null && this.ComputeHash().AsSpan().SequenceEqual(_hash);
		}

		SourceText? current = null;
		foreach (TextDocument document in _documents)
		{
			// Roslyn reads a file when something first needs it. If nothing has, no result depends on what is in it.
			if (!document.TryGetTextVersion(out _))
			{
				continue;
			}

			SourceText loaded = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
			if (current is null)
			{
				// Roslyn's own loader decodes the same bytes to the same text again.
				FileTextLoader loader = new(this.Path, loaded.Encoding);
				TextAndVersion read = await loader
					.LoadTextAndVersionAsync(new LoadTextOptions(loaded.ChecksumAlgorithm), cancellationToken)
					.ConfigureAwait(false);
				current = read.Text;
			}

			if (!loaded.ContentEquals(current))
			{
				return false;
			}
		}

		return true;
	}

	/// <summary>
	/// Opens the file without keeping other programs from changing or deleting it.
	/// </summary>
	/// <returns>The stream, which the caller must dispose.</returns>
	private FileStream OpenRead()
	{
		return new FileStream(this.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
	}

	/// <summary>
	/// Reads the time of the last write and the length from disk.
	/// </summary>
	/// <returns>The time in UTC and the length, which is <see cref="MISSING"/> if the file doesn't exist.</returns>
	private (DateTime LastWriteTime, long Length) ReadMetadata()
	{
		_info.Refresh();

		// The time comes first because reading it throws if the file is inaccessible. Exists would only say that it is missing.
		DateTime lastWriteTime = _info.LastWriteTimeUtc;

		return (lastWriteTime, _info.Exists ? _info.Length : MISSING);
	}
}
