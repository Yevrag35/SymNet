namespace SymNet.Analysis;

/// <summary>
/// Represents the identity of a type that a project in the solution declares.
/// </summary>
/// <remarks>
/// A documentation ID alone doesn't identify a type. Several projects can declare the same name, and a project that
/// targets several frameworks compiles each type once for each of them, possibly with different members.
/// </remarks>
/// <param name="Project">The project and target framework whose compilation declares the type.</param>
/// <param name="DocumentationId">The type's documentation comment ID, such as <c>T:System.String</c>.</param>
/// <param name="SourceFile">
/// The source file of a type with <see langword="file"/> accessibility, or of a type nested in one; otherwise,
/// <see langword="null"/>. Only these types need it, because several files of the same project can each declare one
/// with the same documentation ID.
/// </param>
public sealed record TypeIdentity(ProjectIdentity Project, string DocumentationId, string? SourceFile = null);
