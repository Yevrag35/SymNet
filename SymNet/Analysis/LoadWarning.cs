namespace SymNet.Analysis;

/// <summary>
/// Represents a warning that MSBuild or Roslyn gave while loading a solution, which by itself doesn't make results
/// incomplete.
/// </summary>
/// <remarks>
/// When a project that Roslyn warned about has compile errors, those are reported as a <see cref="LoadProblem"/>.
/// </remarks>
/// <param name="Code">
/// The warning's code, such as <c>NU1903</c>, or <see langword="null"/> if it doesn't have one. Roslyn's never do.
/// </param>
/// <param name="Project">
/// The path of the project file, relative to the solution's folder, with forward slashes, or <see langword="null"/> if
/// the warning doesn't belong to a project.
/// </param>
/// <param name="Message">The text of the warning.</param>
public sealed record LoadWarning(string? Code, string? Project, string Message);
