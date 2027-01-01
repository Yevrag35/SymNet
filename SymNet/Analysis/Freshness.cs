namespace SymNet.Analysis;

/// <summary>
/// Represents the reasons that a loaded solution can differ from the files on disk.
/// </summary>
/// <remarks>
/// There is no value for a solution that is up to date, because nothing can prove that. Where none of these applies, no
/// change was detected, and results have no value at all.
/// </remarks>
public enum Freshness
{
	/// <summary>
	/// At least one of the files that the solution was loaded from has different content now, or doesn't exist anymore.
	/// </summary>
	Stale,

	/// <summary>
	/// Files have changed that can belong to the solution, such as a new source file in the folder of a project. Only loading
	/// the solution again shows whether they do.
	/// </summary>
	PossiblyStale,

	/// <summary>
	/// No change was detected, but some files or folders couldn't be checked.
	/// </summary>
	Unverified,
}
