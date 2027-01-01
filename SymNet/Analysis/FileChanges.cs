namespace SymNet.Analysis;

/// <summary>
/// Represents what is known about the files that have changed since a solution was loaded.
/// </summary>
/// <param name="TotalChanges">The number of files that have changed, including those that aren't listed.</param>
/// <param name="Changes">The first of them, with those that are only possible changes last.</param>
/// <param name="TotalUnverified">
/// The number of files and folders that the last check couldn't look at, including those that aren't listed.
/// </param>
/// <param name="Unverified">The first of them.</param>
public sealed record FileChanges(
	int TotalChanges,
	IReadOnlyList<FileChange> Changes,
	int TotalUnverified,
	IReadOnlyList<UnverifiedPath> Unverified);
