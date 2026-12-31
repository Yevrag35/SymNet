namespace SymNet.Analysis;

/// <summary>
/// Represents the types that implement an interface or derive from a class.
/// </summary>
/// <param name="Type">The interface or the class.</param>
/// <param name="Implementations">
/// For an interface, the classes and structs in the solution that implement it, whether they name it themselves or get it
/// from a base class or another interface. For a class, the classes in the solution that derive from it, whether it is
/// their own base class or that of a class above them. Each entry says which.
/// </param>
/// <param name="LoadProblemCount">
/// The number of problems detected while loading the solution. When it isn't zero, implementations can be missing. Zero doesn't
/// mean that the solution compiles.
/// </param>
public sealed record ImplementationsResult(
	TypeSummary Type,
	IReadOnlyList<ImplementationSummary> Implementations,
	int LoadProblemCount);
