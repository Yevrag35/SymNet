using System.IO.Enumeration;

namespace SymNet.Analysis;

/// <summary>
/// Represents the files and folders that a solution was loaded from, and finds out which of them have changed since.
/// </summary>
/// <remarks>
/// <para>
/// A change that was found once stays, even when it is undone later. Only loading the solution again, which creates a new
/// instance, starts over.
/// </para>
/// <para>
/// A check reads the metadata of every file and folder, but no content unless the metadata is different. The time of a
/// folder changes when a file is added to it, so a folder is only listed again then. FAT file systems don't update it, so
/// new files aren't found on those.
/// </para>
/// <para>
/// Checks can't overlap. While none is running, several threads at once can read what they found and add included files.
/// </para>
/// </remarks>
internal sealed partial class SnapshotFiles
{
	private const int MAX_LISTED = 20;

	// Nearly all of the time of a check is spent on waiting for the file system, which can handle several requests at once. More
	// threads than this gain little, and would take them from a build that runs at the same time.
	private static readonly ParallelOptions s_parallel = new() { MaxDegreeOfParallelism = 4 };

	// Every entry of a folder matters, whatever its attributes are, and a folder that can't be listed has to be reported.
	private static readonly EnumerationOptions s_everyEntry = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

	private readonly Dictionary<string, FileChange> _changes = new(PathComparer);
	private readonly List<TrackedFile> _files;
	private readonly List<TrackedFolder> _folders = [];

	// The source files and folders that were there when the solution was loaded, whether or not a project includes them.
	private readonly HashSet<string> _knownPaths = new(PathComparer);

	// The folders that a build writes to. Source files in them are only tracked if a project lists them.
	private readonly HashSet<string> _outputFolders = new(PathComparer);

	// Queries can find included files at the same time. A check doesn't need this, because none runs during a query.
	private readonly Lock _lock = new();

	// Creating the delegate once keeps it from being allocated by every check.
	private readonly Action<int> _readMetadata;
	private readonly List<UnverifiedPath> _unverified = [];
	private Freshness? _freshness;
	private int _totalUnverified;

	/// <summary>
	/// Gets the comparer for the paths of files and folders on this operating system.
	/// </summary>
	/// <value>The comparer, which only tells upper and lower case apart on Linux.</value>
	public static StringComparer PathComparer { get; } =
		OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

	/// <summary>
	/// Gets how much each check looks at.
	/// </summary>
	/// <value>The number of files, including those that don't exist, and the number of folders.</value>
	public (int Files, int Folders) Count => (_files.Count, _folders.Count);

	/// <summary>
	/// Gets what the checks have found out so far, and what was noticed when an included file was first read.
	/// </summary>
	/// <value>
	/// The reason that the solution can differ from the files, or <see langword="null"/> if no change was detected, which
	/// doesn't mean that there is none.
	/// </value>
	public Freshness? Freshness
	{
		get
		{
			lock (_lock)
			{
				return _freshness;
			}
		}
	}

	/// <summary>
	/// Checks the files and folders for changes.
	/// </summary>
	/// <param name="findAll">
	/// <see langword="true"/> to look at everything; otherwise, <see langword="false"/> to stop at the first change that is
	/// certain to affect the solution, because <see cref="Freshness"/> can't be different after that.
	/// </param>
	/// <param name="cancellationToken">The token that cancels the check.</param>
	/// <returns>The task that completes when <see cref="Freshness"/> has been updated.</returns>
	/// <exception cref="OperationCanceledException">Thrown when the check is canceled.</exception>
	public async Task CheckAsync(bool findAll, CancellationToken cancellationToken)
	{
		_unverified.Clear();
		_totalUnverified = 0;
		_ = Parallel.For(0, _files.Count + _folders.Count, s_parallel, _readMetadata);
		foreach (TrackedFile file in _files)
		{
			if (file.IsReported || file.IsUnchanged)
			{
				continue;
			}

			try
			{
				if (await file.FindChangeAsync(cancellationToken).ConfigureAwait(false) is FileChangeKind change)
				{
					file.IsReported = true;
					this.Report(file.Path, change, isPossible: !file.IsKnownInput);
					if (file.IsKnownInput && !findAll)
					{
						break;
					}
				}
			}
			catch (Exception exception) when (TrackedFile.IsReadError(exception))
			{
				this.ReportUnverified(file.Path, exception);
			}
		}

		this.UpdateFreshness();
		if (findAll || this.Freshness != Analysis.Freshness.Stale)
		{
			this.FindNewSources(createdSince: null);
			this.UpdateFreshness();
		}
	}

	/// <summary>
	/// Gets the changes that the checks have found so far.
	/// </summary>
	/// <param name="getRelativePath">The function that converts a full path to the form used in results.</param>
	/// <returns>The changes, or <see langword="null"/> if there is nothing to report.</returns>
	public FileChanges? GetChanges(Func<string, string> getRelativePath)
	{
		FileChange[] changes;
		lock (_lock)
		{
			if (_freshness is null)
			{
				return null;
			}

			changes = [.. _changes.Values];
		}

		Array.Sort(changes, static (x, y) =>
		{
			int result = x.IsPossible.CompareTo(y.IsPossible);

			return result != 0 ? result : string.CompareOrdinal(x.File, y.File);
		});

		FileChange[] listed = new FileChange[Math.Min(changes.Length, MAX_LISTED)];
		for (int i = 0; i < listed.Length; i++)
		{
			listed[i] = changes[i] with { File = getRelativePath(changes[i].File) };
		}

		UnverifiedPath[] unverified = new UnverifiedPath[_unverified.Count];
		for (int i = 0; i < unverified.Length; i++)
		{
			(string path, string reason) = _unverified[i];
			string relativePath = getRelativePath(path);

			// Most messages contain the full path.
			unverified[i] = new UnverifiedPath(relativePath, reason.Replace(path, relativePath, StringComparison.OrdinalIgnoreCase));
		}

		return new FileChanges(changes.Length, listed, _totalUnverified, unverified);
	}

	/// <summary>
	/// Starts to track a file that documentation includes, once it has been read or is known to be missing.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Roslyn only needs such a file when something asks for the documentation. If the file was written after loading started,
	/// its content isn't what it was then, so this reports the change right away.
	/// </para>
	/// <para>
	/// This is safe to call from several threads at once, but not while a check is running.
	/// </para>
	/// </remarks>
	/// <param name="file">The file, with its state at the time that it was read.</param>
	public void TrackIncluded(TrackedFile file)
	{
		lock (_lock)
		{
			_files.Add(file);
			if (this.IsWrittenSinceLoadStarted(file.LastWriteTime))
			{
				file.IsReported = true;
				this.Report(file.Path, FileChangeKind.Modified, isPossible: false);
				this.UpdateFreshness();
			}
		}
	}

	/// <summary>
	/// Looks for source files that weren't there before in each folder that has changed, and in the new folders in it.
	/// </summary>
	/// <param name="createdSince">
	/// The time in UTC since which a file has to be created to be reported, or <see langword="null"/> to report each of them.
	/// </param>
	private void FindNewSources(DateTime? createdSince)
	{
		// Listing a folder adds the new folders in it to the end, so the loop reaches them too.
		for (int i = 0; i < _folders.Count; i++)
		{
			TrackedFolder folder = _folders[i];
			if (folder.IsUnchanged)
			{
				continue;
			}

			try
			{
				folder.Info.Refresh();
				DateTime lastWriteTime = folder.Info.LastWriteTimeUtc;
				if (lastWriteTime == folder.LastWriteTime)
				{
					continue;
				}

				if (folder.Info.Exists)
				{
					this.ListFolder(folder, createdSince);
				}

				// The time is from before listing the folder, so a file that is added in between is found by the next check.
				folder.LastWriteTime = lastWriteTime;
			}
			catch (Exception exception) when (TrackedFile.IsReadError(exception))
			{
				this.ReportUnverified(folder.Info.FullName, exception);
			}
		}
	}

	/// <summary>
	/// Reports the new source files in a folder, and starts to track the new folders in it.
	/// </summary>
	/// <param name="folder">The folder.</param>
	/// <param name="createdSince">
	/// The time in UTC since which a file has to be created to be reported, or <see langword="null"/> to report each of them.
	/// </param>
	private void ListFolder(TrackedFolder folder, DateTime? createdSince)
	{
		FileSystemEnumerable<(string Path, bool IsFolder, DateTime Created)> entries = new(
			folder.Info.FullName,
			static (ref entry) => (entry.ToFullPath(), entry.IsDirectory, entry.CreationTimeUtc.UtcDateTime),
			s_everyEntry)
		{
			ShouldIncludePredicate = static (ref entry) => entry.IsDirectory
				? CanContainSource(ref entry)
				: entry.FileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase),
		};

		foreach ((string path, bool isFolder, DateTime created) in entries)
		{
			if ((isFolder && (!folder.IsRecursive || _outputFolders.Contains(path))) || !_knownPaths.Add(path))
			{
				continue;
			}

			if (isFolder)
			{
				_folders.Add(new TrackedFolder(path, isRecursive: true));
			}
			else if (createdSince is null || (created >= createdSince && created <= DateTime.UtcNow))
			{
				// A time in the future says nothing about when the file was created.
				this.Report(path, FileChangeKind.Added, isPossible: true);
			}
		}
	}

	/// <summary>
	/// Finds out whether a file or folder needs a closer look.
	/// </summary>
	/// <remarks>
	/// This is safe to call from several threads at once, as long as each of them has an index of its own.
	/// </remarks>
	/// <param name="index">The index of the file, or that of the folder after all the files.</param>
	private void ReadMetadata(int index)
	{
		if (index >= _files.Count)
		{
			_folders[index - _files.Count].UpdateIsUnchanged();
		}
		else if (!_files[index].IsReported)
		{
			_files[index].UpdateIsUnchanged();
		}
	}

	/// <summary>
	/// Adds a change to those that were found, unless it is already known.
	/// </summary>
	/// <param name="path">The full path of the file.</param>
	/// <param name="change">How the file has changed.</param>
	/// <param name="isPossible">Whether only loading the solution again shows if the change affects it.</param>
	private void Report(string path, FileChangeKind change, bool isPossible)
	{
		if (!_changes.TryGetValue(path, out FileChange? known) || (known.IsPossible && !isPossible))
		{
			_changes[path] = new FileChange(path, change, isPossible);
		}
	}

	/// <summary>
	/// Adds a file or folder to those that the current check couldn't look at.
	/// </summary>
	/// <param name="path">The full path.</param>
	/// <param name="exception">The reason.</param>
	private void ReportUnverified(string path, Exception exception)
	{
		_totalUnverified++;
		if (_unverified.Count < MAX_LISTED)
		{
			_unverified.Add(new UnverifiedPath(path, exception.Message));
		}
	}

	/// <summary>
	/// Updates <see cref="Freshness"/> to match what was found.
	/// </summary>
	private void UpdateFreshness()
	{
		bool isStale = false;
		foreach (FileChange change in _changes.Values)
		{
			isStale |= !change.IsPossible;
		}

		_freshness = isStale ? Analysis.Freshness.Stale
			: _changes.Count > 0 ? Analysis.Freshness.PossiblyStale
			: _totalUnverified > 0 ? Analysis.Freshness.Unverified
			: null;
	}

	/// <summary>
	/// Determines whether a project can include source from a folder without naming it.
	/// </summary>
	/// <param name="entry">The entry of the folder.</param>
	/// <returns>
	/// <see langword="false"/> for the folders that the SDK leaves out by default, and for links, which could form a cycle;
	/// otherwise, <see langword="true"/>.
	/// </returns>
	private static bool CanContainSource(ref FileSystemEntry entry)
	{
		return !entry.FileName.StartsWith('.')
			&& !entry.FileName.Equals("node_modules", StringComparison.OrdinalIgnoreCase)
			&& (entry.Attributes & FileAttributes.ReparsePoint) == 0;
	}

	/// <summary>
	/// Represents a folder whose new source files can belong to a project.
	/// </summary>
	private sealed class TrackedFolder
	{
		/// <summary>
		/// Gets the access to the folder's metadata.
		/// </summary>
		/// <value>The same instance each time, so that reading the metadata allocates nothing.</value>
		public DirectoryInfo Info { get; }

		/// <summary>
		/// Gets a value that indicates whether new source files in the folders inside this one matter too.
		/// </summary>
		/// <value><see langword="true"/> if they do; otherwise, <see langword="false"/>.</value>
		public bool IsRecursive { get; }

		/// <summary>
		/// Gets a value that indicates whether the folder had the same time as before when a check last looked.
		/// </summary>
		/// <value>
		/// <see langword="true"/> if it did; otherwise, <see langword="false"/>, which includes a folder that is inaccessible or
		/// that no check has looked at yet.
		/// </value>
		public bool IsUnchanged { get; private set; }

		/// <summary>
		/// Gets or sets the time that the folder had when it was last listed.
		/// </summary>
		/// <value>The time in UTC, or the <see langword="default"/> value if it hasn't been listed yet.</value>
		public DateTime LastWriteTime { get; set; }

		/// <summary>
		/// Initializes a new <see cref="TrackedFolder"/> instance for a folder that hasn't been listed yet.
		/// </summary>
		/// <param name="path">The full path of the folder.</param>
		/// <param name="isRecursive">Whether new source files in the folders inside it matter too.</param>
		public TrackedFolder(string path, bool isRecursive)
		{
			this.Info = new DirectoryInfo(path);
			this.IsRecursive = isRecursive;
		}

		/// <summary>
		/// Updates <see cref="IsUnchanged"/> from the folder's current metadata.
		/// </summary>
		public void UpdateIsUnchanged()
		{
			try
			{
				this.Info.Refresh();
				this.IsUnchanged = this.Info.LastWriteTimeUtc == this.LastWriteTime;
			}
			catch (Exception exception) when (TrackedFile.IsReadError(exception))
			{
				this.IsUnchanged = false;
			}
		}
	}
}
