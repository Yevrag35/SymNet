using SymNet.Analysis;

namespace SymNet.Mcp;

public sealed partial class SolutionTools
{
	/// <summary>
	/// Represents a query that a tool runs, whose expected failures the client gets to see.
	/// </summary>
	private interface IToolQuery : ISolutionQuery
	{
		/// <inheritdoc/>
		static Exception? ISolutionQuery.Translate(AnalysisException exception)
		{
			return CreateMcpException(exception);
		}
	}

	/// <summary>
	/// Represents a call of <c>find_implementations</c>.
	/// </summary>
	/// <param name="TypeId">The identity of the interface or the class.</param>
	/// <param name="DirectOnly">Whether to leave out types that only implement or derive from it through another type.</param>
	/// <param name="MaxResults">The highest number of types to return.</param>
	private readonly record struct FindImplementationsQuery(SymbolIdentity TypeId, bool DirectOnly, int MaxResults)
		: ISolutionQuery<ImplementationsResult>, IToolQuery
	{
		/// <inheritdoc/>
		public Task<ImplementationsResult> RunAsync(LoadedSolution loaded, CancellationToken cancellationToken)
		{
			return SolutionQueries.FindImplementationsAsync(
				loaded,
				this.TypeId,
				this.DirectOnly,
				this.MaxResults,
				cancellationToken);
		}
	}

	/// <summary>
	/// Represents a call of <c>find_members</c>.
	/// </summary>
	/// <param name="Name">The text that the member's name must contain.</param>
	/// <param name="Kind">The only kind of member to find, or <see langword="null"/> to find every kind.</param>
	/// <param name="MaxResults">The highest number of members to return.</param>
	private readonly record struct FindMembersQuery(string Name, MemberKind? Kind, int MaxResults)
		: ISolutionQuery<MemberSearchResult>, IToolQuery
	{
		/// <inheritdoc/>
		public Task<MemberSearchResult> RunAsync(LoadedSolution loaded, CancellationToken cancellationToken)
		{
			return SolutionQueries.FindMembersAsync(loaded, this.Name, this.Kind, this.MaxResults, cancellationToken);
		}
	}

	/// <summary>
	/// Represents a call of <c>find_references</c>.
	/// </summary>
	/// <param name="SymbolId">The identity of the type or the member.</param>
	/// <param name="MaxResults">The highest number of references, and of unresolved uses, to return.</param>
	/// <param name="IncludeUnresolved">Whether to also look for uses of the name that the compiler can't resolve.</param>
	private readonly record struct FindReferencesQuery(SymbolIdentity SymbolId, int MaxResults, bool IncludeUnresolved)
		: ISolutionQuery<ReferencesResult>, IToolQuery
	{
		/// <inheritdoc/>
		public Task<ReferencesResult> RunAsync(LoadedSolution loaded, CancellationToken cancellationToken)
		{
			return SolutionQueries.FindReferencesAsync(
				loaded,
				this.SymbolId,
				this.MaxResults,
				this.IncludeUnresolved,
				cancellationToken);
		}
	}

	/// <summary>
	/// Represents a call of <c>find_types</c>.
	/// </summary>
	/// <param name="Name">The text that the type's name must contain.</param>
	/// <param name="ExactOnly">Whether to find only the types whose whole name is the text.</param>
	/// <param name="MaxResults">The highest number of types to return.</param>
	private readonly record struct FindTypesQuery(string Name, bool ExactOnly, int MaxResults)
		: ISolutionQuery<TypeSearchResult>, IToolQuery
	{
		/// <inheritdoc/>
		public Task<TypeSearchResult> RunAsync(LoadedSolution loaded, CancellationToken cancellationToken)
		{
			return SolutionQueries.FindTypesAsync(loaded, this.Name, this.ExactOnly, this.MaxResults, cancellationToken);
		}
	}

	/// <summary>
	/// Represents a call of <c>get_documentation</c>.
	/// </summary>
	/// <param name="SymbolId">The identity of the type or the member.</param>
	/// <param name="IncludeXml">Whether to also return the XML of the comment.</param>
	private readonly record struct GetDocumentationQuery(SymbolIdentity SymbolId, bool IncludeXml)
		: ISolutionQuery<DocumentationResult>, IToolQuery
	{
		/// <inheritdoc/>
		public Task<DocumentationResult> RunAsync(LoadedSolution loaded, CancellationToken cancellationToken)
		{
			return SolutionQueries.GetDocumentationAsync(loaded, this.SymbolId, this.IncludeXml, cancellationToken);
		}
	}

	/// <summary>
	/// Represents a call of <c>get_type_members</c>.
	/// </summary>
	/// <param name="TypeId">The type's identity.</param>
	private readonly record struct GetTypeMembersQuery(SymbolIdentity TypeId) : ISolutionQuery<TypeMembersResult>, IToolQuery
	{
		/// <inheritdoc/>
		public Task<TypeMembersResult> RunAsync(LoadedSolution loaded, CancellationToken cancellationToken)
		{
			return SolutionQueries.GetTypeMembersAsync(loaded, this.TypeId, cancellationToken);
		}
	}

	/// <summary>
	/// Represents a call of <c>list_projects</c>.
	/// </summary>
	private readonly record struct ListProjectsQuery : ISolutionQuery<SolutionOverview>, IToolQuery
	{
		/// <summary>
		/// Gets a value that indicates whether the host checks every file of the solution before it runs the query.
		/// </summary>
		/// <value>
		/// Always <see langword="true"/>, because the list of changes wouldn't be complete otherwise.
		/// </value>
		public static bool ChecksEveryFile => true;

		/// <inheritdoc/>
		public Task<SolutionOverview> RunAsync(LoadedSolution loaded, CancellationToken cancellationToken)
		{
			return Task.FromResult(SolutionQueries.GetOverview(loaded));
		}
	}
}
