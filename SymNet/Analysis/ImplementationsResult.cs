namespace SymNet.Analysis;

/// <summary>
/// Represents the types that implement an interface or derive from a class.
/// </summary>
/// <param name="Type">The interface or the class.</param>
/// <param name="TotalImplementations">
/// The number of types in the solution that implement the interface or derive from the class. It is higher than the number
/// returned when the search reached its limit or was only for direct ones. A type counts once for each target framework of
/// its project.
/// </param>
/// <param name="TotalDirect">
/// The number of those types whose own declaration names the interface or the class. A search for only those doesn't change
/// either total.
/// </param>
/// <param name="Implementations">
/// For an interface, the classes and structs in the solution that implement it, whether they name it themselves or get it
/// from a base class or another interface. For a class, the classes in the solution that derive from it, whether it is
/// their own base class or that of a class above them. Each entry says which, and the direct ones come first.
/// </param>
/// <param name="LoadProblemCount">
/// The number of problems detected while loading the solution. When it isn't zero, implementations can be missing. Zero doesn't
/// mean that the solution compiles.
/// </param>
/// <param name="Freshness">
/// The reason that the result can be outdated, or <see langword="null"/> if no changed file was detected, which doesn't mean
/// that there is none.
/// </param>
public sealed record ImplementationsResult(
	TypeSummary Type,
	int TotalImplementations,
	int TotalDirect,
	IReadOnlyList<ImplementationSummary> Implementations,
	int LoadProblemCount,
	Freshness? Freshness);
