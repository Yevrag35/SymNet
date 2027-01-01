namespace SymNet.Analysis;

/// <summary>
/// Represents one of the types or members that an ambiguous reference can mean.
/// </summary>
/// <param name="Id">
/// The identity of the type or the member, or <see langword="null"/> if it isn't written in the source of the solution.
/// </param>
/// <param name="DocumentationId">
/// The documentation comment ID of the type or the member, or <see langword="null"/> if <paramref name="Id"/> has it.
/// </param>
public sealed record ReferenceCandidate(SymbolIdentity? Id, string? DocumentationId);
