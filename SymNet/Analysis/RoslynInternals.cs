using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;

namespace SymNet.Analysis;

/// <summary>
/// Provides the parts of Roslyn that SymNet needs but that Roslyn doesn't make public.
/// </summary>
/// <remarks>
/// Nothing outside this class depends on a Roslyn internal. A new version of the Roslyn packages can rename or remove
/// one without notice, which makes the call throw <see cref="MissingMethodException"/>, so tests cover each of them.
/// </remarks>
internal static class RoslynInternals
{
	/// <summary>
	/// Finds the references to a member, and to the members above and below it in its inheritance hierarchy.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The public <see cref="SymbolFinder.FindReferencesAsync(ISymbol, Solution, CancellationToken)"/> also goes back down
	/// from each member that it finds higher up. For an override of <see cref="object.ToString"/>, that means every
	/// override in the solution and in .NET, which can take many seconds. This search only goes away from the member. It
	/// returns the same references to the member itself.
	/// </para>
	/// <para>
	/// Roslyn's own Find All References feature searches this way. The option for it is an internal struct, which
	/// <see cref="UnsafeAccessorTypeAttribute"/> doesn't support. This method sets that option itself. The public
	/// <see cref="SymbolFinder.FindCallersAsync(ISymbol, Solution, CancellationToken)"/> calls it too, but leaves out
	/// references that aren't calls, such as those in <see langword="nameof"/>.
	/// </para>
	/// </remarks>
	/// <param name="member">The method, property, event, or field. Any other symbol has no results.</param>
	/// <param name="solution">The solution to search.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The references, grouped by the member that they refer to.</returns>
	public static Task<ImmutableArray<ReferencedSymbol>> FindMemberReferencesAsync(
		ISymbol member,
		Solution solution,
		CancellationToken cancellationToken)
	{
		return FindCallReferencesAsync(null, solution, member, documents: null, cancellationToken);
	}

	/// <summary>
	/// Determines whether the code at a reference changes the field, property, or event that it refers to.
	/// </summary>
	/// <remarks>
	/// Roslyn works this out for every reference that it finds, but only makes it available to its own features. It
	/// understands deconstruction and <see langword="ref"/> variables, among others. It keeps more about the usage, but in an
	/// internal struct, which <see cref="UnsafeAccessorTypeAttribute"/> doesn't support.
	/// </remarks>
	/// <param name="reference">The reference that Roslyn found.</param>
	/// <returns>
	/// <see langword="true"/> if the code can change it, whether or not it also reads it; otherwise,
	/// <see langword="false"/>.
	/// </returns>
	public static bool IsWrittenTo(ReferenceLocation reference)
	{
		return GetIsWrittenTo(ref reference);
	}

	/// <summary>
	/// Calls the private method of <see cref="SymbolFinder"/> with the same name.
	/// </summary>
	/// <param name="finder">
	/// The parameter that names the class that declares the method. Its value isn't used. C# doesn't allow a static class
	/// as the type of a parameter, so an attribute names it instead.
	/// </param>
	/// <param name="solution">The solution to search.</param>
	/// <param name="symbol">The member to search for.</param>
	/// <param name="documents">The documents to search, or <see langword="null"/> for all of them.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The references, grouped by the member that they refer to.</returns>
	[UnsafeAccessor(UnsafeAccessorKind.StaticMethod)]
	private static extern Task<ImmutableArray<ReferencedSymbol>> FindCallReferencesAsync(
		[UnsafeAccessorType("Microsoft.CodeAnalysis.FindSymbols.SymbolFinder, Microsoft.CodeAnalysis.Workspaces")] object? finder,
		Solution solution,
		ISymbol symbol,
		IImmutableSet<Document>? documents,
		CancellationToken cancellationToken);

	/// <summary>
	/// Gets the internal <c>IsWrittenTo</c> property of a reference.
	/// </summary>
	/// <param name="reference">The reference.</param>
	/// <returns>The value of the property.</returns>
	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_IsWrittenTo")]
	private static extern bool GetIsWrittenTo(ref ReferenceLocation reference);
}
