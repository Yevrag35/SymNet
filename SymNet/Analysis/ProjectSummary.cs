namespace SymNet.Analysis;

/// <summary>
/// Represents one project of a loaded solution, as compiled for one target framework.
/// </summary>
/// <param name="Id">The project's identity.</param>
/// <param name="AssemblyName">The name of the assembly that the project compiles to.</param>
/// <param name="Language">The project's programming language.</param>
/// <param name="ProjectReferences">
/// The projects that this one references, each with the target framework that the reference resolves to.
/// </param>
public sealed record ProjectSummary(
	ProjectIdentity Id,
	string AssemblyName,
	string Language,
	IReadOnlyList<ProjectIdentity> ProjectReferences);
