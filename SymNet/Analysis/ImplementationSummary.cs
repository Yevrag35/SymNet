namespace SymNet.Analysis;

/// <summary>
/// Represents a type that implements an interface or derives from a class, and how it does.
/// </summary>
/// <remarks>
/// <para>
/// A type can get an interface in several ways at once, such as by naming it again although its base class already
/// implements it. Each of them is included. A class derives from another one in a single way, so either
/// <paramref name="IsDirect"/> is <see langword="true"/> or <paramref name="InheritedFrom"/> has its base class.
/// </para>
/// <para>
/// <paramref name="InheritedFrom"/> has one entry for each definition. A type that names a generic interface several times
/// with different type arguments has a single entry for it. Interfaces that only share a name, because different projects,
/// target frameworks, or files with file-local types declare them, have an entry each.
/// </para>
/// <para>
/// If the base class brings the interface with it, it is the first entry. The interfaces follow in the ordinal order of
/// their names, then of their projects with the target framework, and then of the source files of file-local types. The
/// order in which the type's declaration names them makes no difference, so the entries are in the same order each time
/// that the solution is loaded.
/// </para>
/// </remarks>
/// <param name="Type">The class or struct that implements the interface, or the class that derives from the class.</param>
/// <param name="IsDirect">
/// <see langword="true"/> if the type's own declaration names the interface or the class; otherwise,
/// <see langword="false"/>.
/// </param>
/// <param name="InheritedFrom">
/// The base class and the interfaces in the type's own declaration that bring the requested type with them, or an empty
/// list if there are none. Only the nearest types are included, and only those that the solution declares. A base class is
/// an implementation too. Unless the search left it out, it has an entry of its own that says where it gets the requested
/// type.
/// </param>
public sealed record ImplementationSummary(
	TypeSummary Type,
	bool IsDirect,
	IReadOnlyList<TypeSummary> InheritedFrom);
