namespace SymNet.Analysis;

/// <summary>
/// Represents a member that is directly connected to another one through inheritance.
/// </summary>
/// <param name="Relation">
/// What the other member does with this one: <c>Implements</c>, <c>Overrides</c>, <c>ImplementedBy</c>, or
/// <c>OverriddenBy</c>.
/// </param>
/// <param name="Member">The member.</param>
public sealed record RelatedMember(string Relation, SymbolSummary Member);
