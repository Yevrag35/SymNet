using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;

namespace SymNet.Analysis;

/// <summary>
/// Provides the parts of Roslyn that SymNet needs but that Roslyn doesn't make public.
/// </summary>
/// <remarks>
/// <para>
/// Nothing outside this class depends on a Roslyn internal. A new version of the Roslyn packages can rename, change, or
/// remove one without notice, so tests cover each of them.
/// </para>
/// <para>
/// When that happens anyway, each method does the best that it can without the internal, and always says so. It uses a
/// public part of Roslyn only if that gives the same results. Otherwise, it reports that the information is unavailable,
/// and never guesses.
/// </para>
/// <para>
/// Only a failure to find an internal counts as an incompatibility. The runtime throws that at the call itself. The
/// internals that do real work are asynchronous, so their own errors are in the task that they return, which is always
/// awaited where nothing catches them.
/// </para>
/// <para>
/// The accessors are marked <see langword="safe"/> because a caller has nothing to guarantee. The runtime only binds one
/// to a member with exactly the declared signature, and it checks the type of an argument that
/// <see cref="UnsafeAccessorTypeAttribute"/> only names. A mismatch throws an exception, and never reads or writes the
/// wrong memory.
/// </para>
/// </remarks>
internal sealed class RoslynInternals
{
	/// <summary>
	/// Gets the instance that uses the internals of the current version of Roslyn.
	/// </summary>
	/// <value>The shared instance.</value>
	public static RoslynInternals Default { get; } = new();

	/// <summary>
	/// Gets the function that calls the internal method that returns what the source generators of a project did.
	/// </summary>
	/// <value>The function, which only tests replace.</value>
	public Func<Project, CancellationToken, ValueTask<GeneratorDriverRunResult?>> GeneratorRunAccessor { get; init; } =
		static (project, cancellationToken) => GetSourceGeneratorRunResultAsync(project, cancellationToken);

	/// <summary>
	/// Gets the function that calls the internal property that says whether a reference changes what it refers to.
	/// </summary>
	/// <value>The function, which only tests replace.</value>
	public Func<ReferenceLocation, bool> IsWrittenToAccessor { get; init; } =
		static reference => GetIsWrittenTo(ref reference);

	/// <summary>
	/// Gets the function that calls the internal search for the references to a member.
	/// </summary>
	/// <value>The function, which only tests replace.</value>
	public Func<ISymbol, Solution, CancellationToken, Task<ImmutableArray<ReferencedSymbol>>> MemberReferencesAccessor { get; init; } =
		static (member, solution, cancellationToken) =>
			FindCallReferencesAsync(null, solution, member, documents: null, cancellationToken);

	/// <summary>
	/// Gets the function that calls the internal method that says why a document couldn't be read.
	/// </summary>
	/// <value>The function, which only tests replace.</value>
	public Func<TextDocument, CancellationToken, Task<string?>> ReadErrorAccessor { get; init; } =
		static (document, cancellationToken) =>
			GetFailedToLoadExceptionMessageAsync(GetState(document), cancellationToken);

	/// <summary>
	/// Finds the references to a member, and to other members in its inheritance hierarchy.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The public <see cref="SymbolFinder.FindReferencesAsync(ISymbol, Solution, CancellationToken)"/> also goes back down
	/// from each member that it finds higher up. For an override of <see cref="object.ToString"/>, that means every
	/// override in the solution and in .NET, which can take many seconds. The internal search only goes away from the
	/// member. It returns the same references to the member itself.
	/// </para>
	/// <para>
	/// Roslyn's own Find All References feature searches this way. The option for it is an internal struct, which
	/// <see cref="UnsafeAccessorTypeAttribute"/> doesn't support. The internal method sets that option itself. The public
	/// <see cref="SymbolFinder.FindCallersAsync(ISymbol, Solution, CancellationToken)"/> calls it too, but leaves out
	/// references that aren't calls, such as those in <see langword="nameof"/>.
	/// </para>
	/// <para>
	/// Without the internal search, this method uses the public one. That one looks for each member on its own as well, so
	/// it only adds groups for more members. The accessors of properties are the exception. The internal search tells apart
	/// which accessor each use of the property calls, but the public one doesn't.
	/// </para>
	/// </remarks>
	/// <param name="member">The method, property, event, or field. Any other symbol has no results.</param>
	/// <param name="solution">The solution to search.</param>
	/// <param name="limitations">The set to add a description to if the internal search isn't available.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>
	/// The references, grouped by the member that they refer to. Only the references to <paramref name="member"/> itself are
	/// always the same. Which other members have a group depends on the search.
	/// </returns>
	/// <exception cref="AnalysisException">
	/// Thrown when the internal search isn't available and <paramref name="member"/> is an accessor of a property.
	/// </exception>
	public async Task<ImmutableArray<ReferencedSymbol>> FindMemberReferencesAsync(
		ISymbol member,
		Solution solution,
		ISet<string> limitations,
		CancellationToken cancellationToken)
	{
		Task<ImmutableArray<ReferencedSymbol>> search;
		try
		{
			search = this.MemberReferencesAccessor(member, solution, cancellationToken);
		}
		catch (Exception exception) when (IsIncompatibility(exception))
		{
			if (member is IMethodSymbol { AssociatedSymbol: IPropertySymbol })
			{
				throw new AnalysisException(
					$"SymNet can't find the uses of one accessor. Search for its property instead. {Describe(exception)}",
					exception);
			}

			_ = limitations.Add(
				"These references were found with a slower search, which finds the same ones. It can take much longer for a member "
					+ $"that overrides or implements one from .NET, such as ToString. {Describe(exception)}");

			return [.. await SymbolFinder.FindReferencesAsync(member, solution, cancellationToken).ConfigureAwait(false)];
		}

		return await search.ConfigureAwait(false);
	}

	/// <summary>
	/// Gets what each source generator did when Roslyn compiled a project.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Roslyn runs the source generators as a part of compiling the project, and leaves out the source of one that throws an
	/// exception. It keeps the exception, but only makes it available to its own features. Running the source generators again
	/// with a public <see cref="GeneratorDriver"/> would take time, and could end differently.
	/// </para>
	/// <para>
	/// This returns the result of the run that the compilation comes from. If the project isn't compiled yet, this method
	/// compiles it.
	/// </para>
	/// <para>
	/// The result refers to the source generators, and to the exceptions that they threw. Keeping any of that for longer than
	/// the solution also keeps their assemblies from being unloaded.
	/// </para>
	/// </remarks>
	/// <param name="project">The project.</param>
	/// <param name="cancellationToken">The token that cancels compiling the project.</param>
	/// <returns>The result, or <see langword="null"/> if the project has no source generators.</returns>
	/// <exception cref="RoslynIncompatibleException">
	/// Thrown when Roslyn doesn't have this information in the form that SymNet expects. Nothing public can replace it.
	/// </exception>
	public async Task<GeneratorDriverRunResult?> GetGeneratorRunAsync(Project project, CancellationToken cancellationToken)
	{
		ValueTask<GeneratorDriverRunResult?> run;
		try
		{
			run = this.GeneratorRunAccessor(project, cancellationToken);
		}
		catch (Exception exception) when (IsIncompatibility(exception))
		{
			throw new RoslynIncompatibleException(Describe(exception), exception);
		}

		return await run.ConfigureAwait(false);
	}

	/// <summary>
	/// Gets the reason that Roslyn couldn't read the file of a document.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Roslyn gives a document that it can't read an empty text, and doesn't report that anywhere public. It keeps the
	/// message of the error for its own features, one of which turns it into a diagnostic.
	/// </para>
	/// <para>
	/// The message is from the first time that the text was needed, so it doesn't change when the file does. If nothing has
	/// needed the text yet, this method makes Roslyn read the file, which takes about a second when that keeps failing.
	/// </para>
	/// </remarks>
	/// <param name="document">The document.</param>
	/// <param name="cancellationToken">The token that cancels reading the file.</param>
	/// <returns>
	/// The message of the error, or <see langword="null"/> if the file was read or the document doesn't come from a file.
	/// </returns>
	/// <exception cref="RoslynIncompatibleException">
	/// Thrown when Roslyn doesn't have this information in the form that SymNet expects. Nothing public can replace it.
	/// </exception>
	public async Task<string?> GetReadErrorAsync(TextDocument document, CancellationToken cancellationToken)
	{
		Task<string?> error;
		try
		{
			error = this.ReadErrorAccessor(document, cancellationToken);
		}
		catch (Exception exception) when (IsIncompatibility(exception))
		{
			throw new RoslynIncompatibleException(Describe(exception), exception);
		}

		return await error.ConfigureAwait(false);
	}

	/// <summary>
	/// Determines whether the code at a reference changes the field, property, or event that it refers to.
	/// </summary>
	/// <remarks>
	/// Roslyn works this out for every reference that it finds, but only makes it available to its own features. It
	/// understands deconstruction and <see langword="ref"/> variables, among others. Nothing public gives the same answer.
	/// It keeps more about the usage, but in an internal struct, which <see cref="UnsafeAccessorTypeAttribute"/> doesn't
	/// support.
	/// </remarks>
	/// <param name="reference">The reference that Roslyn found.</param>
	/// <param name="limitations">The set to add a description to if Roslyn doesn't make this available.</param>
	/// <returns>
	/// <see langword="true"/> if the code can change it, whether or not it also reads it; <see langword="false"/> if it
	/// can't; or <see langword="null"/> if there is no way to know.
	/// </returns>
	public bool? IsWrittenTo(ReferenceLocation reference, ISet<string> limitations)
	{
		try
		{
			return this.IsWrittenToAccessor(reference);
		}
		catch (Exception exception) when (IsIncompatibility(exception))
		{
			_ = limitations.Add(
				"SymNet can't tell whether code reads or changes this member, so the usage of those references is Unknown. Look at "
					+ $"the text of each one instead. {Describe(exception)}");

			return null;
		}
	}

	/// <summary>
	/// Describes an incompatibility to the client.
	/// </summary>
	/// <param name="exception">The exception that the runtime threw.</param>
	/// <returns>The sentence to end a message with.</returns>
	private static string Describe(Exception exception)
	{
		return $"The cause is that SymNet isn't compatible with the version of Roslyn that it uses: {exception.Message}";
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
	private static extern safe Task<ImmutableArray<ReferencedSymbol>> FindCallReferencesAsync(
		[UnsafeAccessorType("Microsoft.CodeAnalysis.FindSymbols.SymbolFinder, Microsoft.CodeAnalysis.Workspaces")] object? finder,
		Solution solution,
		ISymbol symbol,
		IImmutableSet<Document>? documents,
		CancellationToken cancellationToken);

	/// <summary>
	/// Calls the internal method of <c>TextDocumentState</c> with the same name.
	/// </summary>
	/// <param name="state">The state of the document, from <see cref="GetState"/>.</param>
	/// <param name="cancellationToken">The token that cancels reading the file.</param>
	/// <returns>The message of the error, or <see langword="null"/> if there wasn't one.</returns>
	[UnsafeAccessor(UnsafeAccessorKind.Method)]
	private static extern safe Task<string?> GetFailedToLoadExceptionMessageAsync(
		[UnsafeAccessorType("Microsoft.CodeAnalysis.TextDocumentState, Microsoft.CodeAnalysis.Workspaces")] object state,
		CancellationToken cancellationToken);

	/// <summary>
	/// Gets the internal <c>IsWrittenTo</c> property of a reference.
	/// </summary>
	/// <param name="reference">The reference.</param>
	/// <returns>The value of the property.</returns>
	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_IsWrittenTo")]
	private static extern safe bool GetIsWrittenTo(ref ReferenceLocation reference);

	/// <summary>
	/// Calls the internal method of <see cref="Project"/> with the same name.
	/// </summary>
	/// <param name="project">The project.</param>
	/// <param name="cancellationToken">The token that cancels compiling the project.</param>
	/// <returns>The result, or <see langword="null"/> if the project has no source generators.</returns>
	[UnsafeAccessor(UnsafeAccessorKind.Method)]
	private static extern safe ValueTask<GeneratorDriverRunResult?> GetSourceGeneratorRunResultAsync(
		Project project,
		CancellationToken cancellationToken);

	/// <summary>
	/// Gets the internal <c>State</c> property of a document.
	/// </summary>
	/// <param name="document">The document.</param>
	/// <returns>The value of the property, whose type is internal too.</returns>
	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_State")]
	[return: UnsafeAccessorType("Microsoft.CodeAnalysis.TextDocumentState, Microsoft.CodeAnalysis.Workspaces")]
	private static extern safe object GetState(TextDocument document);

	/// <summary>
	/// Determines whether the runtime threw an exception because it couldn't find what an accessor refers to.
	/// </summary>
	/// <remarks>
	/// These are all the ways that a call to an accessor fails when Roslyn changes: the member is gone or has another
	/// signature, its type is gone, or its type became a struct.
	/// </remarks>
	/// <param name="exception">The exception from calling the accessor.</param>
	/// <returns>
	/// <see langword="true"/> if Roslyn doesn't have what the accessor refers to; otherwise, <see langword="false"/>.
	/// </returns>
	private static bool IsIncompatibility(Exception exception)
	{
		return exception is MissingMethodException or TypeLoadException or NotSupportedException;
	}
}
