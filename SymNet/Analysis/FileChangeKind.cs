namespace SymNet.Analysis;

/// <summary>
/// Represents the ways that a file can have changed since a solution was loaded.
/// </summary>
/// <remarks>
/// A file that was renamed or moved is two changes: its old path was deleted, and its new one was added.
/// </remarks>
public enum FileChangeKind
{
	/// <summary>
	/// The file didn't exist when the solution was loaded.
	/// </summary>
	Added,

	/// <summary>
	/// The file doesn't exist anymore.
	/// </summary>
	Deleted,

	/// <summary>
	/// The file has different content.
	/// </summary>
	Modified,
}
