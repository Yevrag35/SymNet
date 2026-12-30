namespace SymNet.Analysis;

/// <summary>
/// Represents the identity of a type or a member that a project in the solution declares.
/// </summary>
/// <remarks>
/// A documentation ID alone doesn't identify a symbol. Several projects can declare the same name, and a project that
/// targets several frameworks compiles each type once for each of them, possibly with different members.
/// </remarks>
/// <param name="Project">The project and target framework whose compilation declares the symbol.</param>
/// <param name="DocumentationId">
/// The symbol's documentation comment ID, such as <c>T:System.String</c> or <c>M:System.String.Trim</c>. The ID of a
/// member includes the type that declares it.
/// </param>
/// <param name="SourceFile">
/// The source file of a type with <see langword="file"/> accessibility, or of anything declared in one; otherwise,
/// <see langword="null"/>. Only these symbols need it, because several files of the same project can each declare one
/// with the same documentation ID.
/// </param>
public sealed record SymbolIdentity(ProjectIdentity Project, string DocumentationId, string? SourceFile = null);
