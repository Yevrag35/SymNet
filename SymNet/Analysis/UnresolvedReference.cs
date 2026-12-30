namespace SymNet.Analysis;

/// <summary>
/// Represents a place in the source that uses a name that the compiler couldn't connect to anything.
/// </summary>
/// <param name="Project">The project and target framework whose compilation contains the name.</param>
/// <param name="Location">The place of the name.</param>
/// <param name="Column">The column number, starting from one, which tells names on the same line apart.</param>
/// <param name="Text">
/// The line of source, without its indentation. It ends in three periods if the line was too long to include completely.
/// </param>
/// <param name="Reason">
/// <c>Dynamic</c> if the name is only looked up at run time, or <c>NotFound</c> if the code has an error, such as a type
/// that is missing. The error can be somewhere else, because a value of a missing type has no members that are known.
/// </param>
public sealed record UnresolvedReference(
	ProjectIdentity Project,
	SourceLocation Location,
	int Column,
	string Text,
	string Reason);
