namespace SymNet.Analysis;

/// <summary>
/// Represents a reason that the results from a loaded solution can be incomplete.
/// </summary>
/// <param name="Kind">
/// The kind of problem: <c>Failure</c> or <c>Warning</c> when it comes from evaluating the project files, or
/// <c>CompileErrors</c> when a project loaded but its declarations don't compile.
/// </param>
/// <param name="Message">The description of the problem.</param>
public sealed record LoadProblem(string Kind, string Message);
