namespace SymNet.Analysis;

/// <summary>
/// Represents the kinds of members that a search can be limited to.
/// </summary>
/// <remarks>
/// These are broader than the kinds in results, so that a search for one of them doesn't leave out a member that source
/// declares in a less common way.
/// </remarks>
public enum MemberKind
{
	/// <summary>
	/// The constructors, including static ones.
	/// </summary>
	Constructor,

	/// <summary>
	/// The events, including explicit interface implementations.
	/// </summary>
	Event,

	/// <summary>
	/// The fields, including constants and the members of an enum.
	/// </summary>
	Field,

	/// <summary>
	/// The methods, including explicit interface implementations and finalizers.
	/// </summary>
	Method,

	/// <summary>
	/// The operators, including conversions and explicit interface implementations.
	/// </summary>
	Operator,

	/// <summary>
	/// The properties, including indexers and explicit interface implementations.
	/// </summary>
	Property,
}
