using System.Text.Json.Serialization;

namespace SymNet.Analysis;

/// <summary>
/// Represents one place in a source file that refers to a type or a member.
/// </summary>
/// <param name="Line">The line number, starting from one.</param>
/// <param name="Column">The column number, starting from one, which tells references on the same line apart.</param>
/// <param name="Usage">What the code does with the type or the member.</param>
/// <param name="Text">
/// The line of source, without its indentation. It ends in three periods if the line was too long to include completely.
/// </param>
/// <param name="IsImplicit">
/// <see langword="true"/> if the source doesn't name what it refers to, such as the <c>Dispose</c> method in a
/// <see langword="using"/> statement; otherwise, <see langword="false"/>, which JSON leaves out.
/// </param>
/// <param name="IsCandidate">
/// <see langword="true"/> if the code has an error and this is only one of the things it might refer to, such as a
/// method that is called with the wrong arguments; otherwise, <see langword="false"/>, which JSON leaves out.
/// </param>
public sealed record ReferenceSummary(
	int Line,
	int Column,
	ReferenceUsage Usage,
	string Text,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsImplicit,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsCandidate);
