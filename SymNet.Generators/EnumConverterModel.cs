using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace SymNet.Generators;

/// <summary>
/// Represents everything that the source of one converter depends on.
/// </summary>
/// <remarks>
/// It has no symbols, syntax, or locations. Those are different after every edit, and would keep a whole compilation in
/// memory.
/// </remarks>
/// <param name="Namespace">The converter's namespace, or <see langword="null"/> if it is the global one.</param>
/// <param name="ClassName">The name of the converter's class, as it has to be written in C#.</param>
/// <param name="FileName">The name of the generated file.</param>
/// <param name="EnumType">The enum's complete name, as it has to be written in C#.</param>
/// <param name="IsWide">Whether the enum's values have 64 bits.</param>
/// <param name="Lowest">The bits of the lowest value, with its sign extended to 64 bits.</param>
/// <param name="Names">
/// The JSON names of the values from the lowest to the highest one, with <see langword="null"/> for each number between
/// them that isn't a value.
/// </param>
internal sealed record EnumConverterModel(
	string? Namespace,
	string ClassName,
	string FileName,
	string EnumType,
	bool IsWide,
	ulong Lowest,
	EquatableArray<string?> Names);

/// <summary>
/// Represents a reason that no converter can be generated.
/// </summary>
/// <param name="Descriptor">The kind of problem.</param>
/// <param name="FilePath">The path of the source file that the problem is in.</param>
/// <param name="Span">The position of the problem in the file.</param>
/// <param name="LineSpan">The lines and columns of that position.</param>
/// <param name="Arguments">The values for the placeholders in the descriptor's message.</param>
internal sealed record ConverterProblem(
	DiagnosticDescriptor Descriptor,
	string FilePath,
	TextSpan Span,
	LinePositionSpan LineSpan,
	EquatableArray<string> Arguments)
{
	/// <summary>
	/// Creates a problem at the position of a token.
	/// </summary>
	/// <param name="descriptor">The kind of problem.</param>
	/// <param name="token">The token to report the problem on.</param>
	/// <param name="arguments">The values for the placeholders in the descriptor's message.</param>
	/// <returns>The problem.</returns>
	public static ConverterProblem Create(DiagnosticDescriptor descriptor, SyntaxToken token, params string[] arguments)
	{
		FileLinePositionSpan position = token.SyntaxTree!.GetLineSpan(token.Span);

		return new ConverterProblem(
			descriptor,
			position.Path,
			token.Span,
			position.Span,
			new EquatableArray<string>(ImmutableArray.Create(arguments)));
	}

	/// <summary>
	/// Creates the diagnostic that shows the problem to a user.
	/// </summary>
	/// <returns>The diagnostic.</returns>
	public Diagnostic ToDiagnostic()
	{
		string[] arguments = new string[this.Arguments.Items.Length];
		this.Arguments.Items.CopyTo(arguments);

		return Diagnostic.Create(this.Descriptor, Location.Create(this.FilePath, this.Span, this.LineSpan), arguments);
	}
}

/// <summary>
/// Represents what the generator found out about one class with the attribute, which is either a converter to generate or
/// a problem.
/// </summary>
/// <param name="Model">The converter to generate, or <see langword="null"/> if there is a problem.</param>
/// <param name="Problem">The problem, or <see langword="null"/> if there is none.</param>
internal sealed record AnalyzedConverter(EnumConverterModel? Model, ConverterProblem? Problem);
