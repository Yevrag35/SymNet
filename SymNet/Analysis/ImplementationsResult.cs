namespace SymNet.Analysis;

/// <summary>
/// Represents the types that implement an interface.
/// </summary>
/// <param name="Interface">The interface.</param>
/// <param name="Implementations">
/// The classes and structs in the solution that implement the interface, whether they name it themselves or get it from
/// a base class or another interface. Each entry says which.
/// </param>
/// <param name="LoadProblemCount">
/// The number of problems found while loading the solution. When it isn't zero, implementations can be missing.
/// </param>
public sealed record ImplementationsResult(
	TypeSummary Interface,
	IReadOnlyList<ImplementationSummary> Implementations,
	int LoadProblemCount);
