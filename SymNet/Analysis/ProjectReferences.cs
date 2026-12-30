namespace SymNet.Analysis;

/// <summary>
/// Represents the references in one project.
/// </summary>
/// <param name="Project">The project and target framework whose compilation contains the references.</param>
/// <param name="Files">The source files that contain them.</param>
public sealed record ProjectReferences(ProjectIdentity Project, IReadOnlyList<FileReferences> Files);
