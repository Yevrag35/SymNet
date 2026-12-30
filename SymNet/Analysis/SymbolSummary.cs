namespace SymNet.Analysis;

/// <summary>
/// Represents a type or a member that another result mentions, with the IDs to ask about it.
/// </summary>
/// <param name="Name">The name of the type, or the signature of the member with the type that declares it.</param>
/// <param name="TypeId">
/// The identity of the type, or of the type that declares the member. It is <see langword="null"/> if no project in the
/// solution declares it, such as for a type from .NET or a package.
/// </param>
/// <param name="MemberId">
/// The member's documentation comment ID, or <see langword="null"/> if this is a type or isn't declared in the solution.
/// </param>
public sealed record SymbolSummary(string Name, TypeIdentity? TypeId, string? MemberId);
