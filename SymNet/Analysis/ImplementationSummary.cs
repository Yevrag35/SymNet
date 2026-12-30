namespace SymNet.Analysis;

/// <summary>
/// Represents a type that implements an interface, and how it gets the interface.
/// </summary>
/// <remarks>
/// A type can get an interface in several ways at once, such as by naming it again although its base class already
/// implements it. Each of them is included.
/// </remarks>
/// <param name="Type">The class or struct that implements the interface.</param>
/// <param name="IsDirect">
/// <see langword="true"/> if the type's own declaration names the interface; otherwise, <see langword="false"/>.
/// </param>
/// <param name="InheritedFrom">
/// The base class and the interfaces in the type's own declaration that bring the interface with them, or an empty list
/// if there are none. Only the nearest types are included. A base class is an implementation too, with an entry of its
/// own that says where it gets the interface.
/// </param>
public sealed record ImplementationSummary(
	TypeSummary Type,
	bool IsDirect,
	IReadOnlyList<TypeSummary> InheritedFrom);
