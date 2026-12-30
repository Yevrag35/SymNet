namespace SymNet.Analysis;

/// <summary>
/// Represents one place in the source that refers to a type or a member.
/// </summary>
/// <param name="Project">The project and target framework whose compilation contains the reference.</param>
/// <param name="Location">The place of the reference.</param>
/// <param name="Column">The column number, starting from one, which tells references on the same line apart.</param>
/// <param name="Text">
/// The line of source, without its indentation. It ends in three periods if the line was too long to include completely.
/// </param>
/// <param name="Container">
/// The member that contains the reference, the type if it isn't in a member, or <see langword="null"/> if it isn't in a
/// type either, such as in a using directive.
/// </param>
/// <param name="IsImplicit">
/// <see langword="true"/> if the source doesn't name what it refers to, such as the <c>Dispose</c> method in a
/// <see langword="using"/> statement; otherwise, <see langword="false"/>.
/// </param>
/// <param name="IsCandidate">
/// <see langword="true"/> if the code has an error and this is only one of the things it might refer to, such as a
/// method that is called with the wrong arguments; otherwise, <see langword="false"/>.
/// </param>
public sealed record ReferenceSummary(
	ProjectIdentity Project,
	SourceLocation Location,
	int Column,
	string Text,
	SymbolSummary? Container,
	bool IsImplicit,
	bool IsCandidate);
