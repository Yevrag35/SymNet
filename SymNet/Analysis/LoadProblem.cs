namespace SymNet.Analysis;

/// <summary>
/// Represents a reason that the results from a loaded solution can be incomplete.
/// </summary>
/// <remarks>
/// Loading a solution doesn't compile all of it, so the absence of problems only means that none were detected.
/// </remarks>
/// <param name="Kind">
/// The kind of problem: <c>Failure</c> when the solution or one of its projects didn't load completely,
/// <c>MissingAnalyzer</c> when a project uses analyzers or source generators that don't exist, <c>FailedAnalyzer</c> when one
/// exists but it or an assembly that it needs couldn't be loaded, <c>FailedGenerator</c> when a source generator threw an
/// exception, <c>GeneratorError</c> when one finished but reported an error, which can mean that it didn't generate everything,
/// <c>UnverifiedGenerator</c> when SymNet has no way to check whether one did either, <c>MissingSource</c> when a project lists
/// source files that couldn't be read, <c>UnverifiedSource</c> when SymNet has no way to check whether the source files were
/// read, or <c>CompileErrors</c> when a project loaded but doesn't compile.
/// </param>
/// <param name="Message">The description of the problem.</param>
public sealed record LoadProblem(string Kind, string Message);
