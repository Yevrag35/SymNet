using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace SymNet.Analysis;

public static partial class SolutionQueries
{
	/// <summary>
	/// Adds members to a list in the order of their display names, then of their projects, and then of their source files.
	/// </summary>
	/// <param name="related">The list to add to.</param>
	/// <param name="relation">How the members are connected to the member that was asked about.</param>
	/// <param name="members">The members.</param>
	private static void AddInOrder(
		List<(string Relation, SymbolKey Member)> related,
		string relation,
		Dictionary<SymbolKey, ISymbol> members)
	{
		(string Name, SymbolKey Key)[] order = new (string Name, SymbolKey Key)[members.Count];
		int count = 0;
		foreach ((SymbolKey key, ISymbol member) in members)
		{
			order[count++] = (members.Count == 1 ? "" : member.ToDisplayString(), key);
		}

		// Projects are in a different order each time that a solution is loaded, so nothing here can depend on that.
		Array.Sort(order, static (x, y) =>
		{
			int result = string.CompareOrdinal(x.Name, y.Name);
			if (result == 0)
			{
				result = string.CompareOrdinal(x.Key.Project?.ToString(), y.Key.Project?.ToString());
			}

			return result != 0 ? result : string.CompareOrdinal(x.Key.SourceFile, y.Key.SourceFile);
		});

		foreach ((_, SymbolKey key) in order)
		{
			related.Add((relation, key));
		}
	}

	/// <summary>
	/// Determines whether another class can override a member.
	/// </summary>
	/// <param name="member">The member.</param>
	/// <returns><see langword="true"/> if it can; otherwise, <see langword="false"/>.</returns>
	private static bool CanBeOverridden(ISymbol member)
	{
		return (member.IsVirtual || member.IsAbstract || member.IsOverride)
			&& !member.IsSealed
			&& member.ContainingType is { TypeKind: TypeKind.Class, IsSealed: false };
	}

	/// <summary>
	/// Finds the interface members that a member, and each of those that it overrides, implement.
	/// </summary>
	/// <remarks>
	/// A class can also implement an interface with a member that it inherits, even if nothing in the class that declares the
	/// member says so. This goes through the derived classes to find those interfaces. A class from outside the solution has too
	/// many, and only counts for its own interfaces.
	/// </remarks>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="chain">The member, followed by the one that it overrides, the one that that overrides, and so on.</param>
	/// <param name="keys">The identities of the members that are already known.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The interface members for each member of <paramref name="chain"/>, in the same order.</returns>
	private static async Task<Dictionary<SymbolKey, ISymbol>[]> FindImplementedMembersAsync(
		LoadedSolution loaded,
		List<ISymbol> chain,
		SymbolKeys keys,
		CancellationToken cancellationToken)
	{
		string name = chain[0].Name;
		Dictionary<SymbolKey, ISymbol>[] implemented = new Dictionary<SymbolKey, ISymbol>[chain.Count];
		Dictionary<SymbolKey, int> positions = [];
		ISymbol? topmost = null;
		for (int i = 0; i < chain.Count; i++)
		{
			implemented[i] = [];

			// An explicit implementation is never one of anything else, and nothing can override it.
			foreach (ISymbol interfaceMember in GetExplicitImplementations(chain[i]))
			{
				_ = implemented[i].TryAdd(keys.Get(interfaceMember), interfaceMember);
			}

			if (implemented[i].Count > 0)
			{
				continue;
			}

			SymbolKey key = keys.Get(chain[i]);
			positions.Add(key, i);
			if (key.Project is null)
			{
				AddImplemented(chain[i].ContainingType.OriginalDefinition);
			}
			else
			{
				topmost = chain[i];
			}
		}

		if (topmost is null)
		{
			return implemented;
		}

		if (topmost.ContainingType.IsSealed)
		{
			AddImplemented(topmost.ContainingType.OriginalDefinition);

			return implemented;
		}

		List<(IAssemblySymbol Assembly, INamedTypeSymbol Requested)> assemblies = await FindDependentAssembliesAsync(
			loaded,
			loaded.Solution.GetProject(topmost.ContainingAssembly, cancellationToken)!,
			topmost.ContainingType.OriginalDefinition,
			cancellationToken).ConfigureAwait(false);
		foreach ((INamedTypeSymbol type, INamedTypeSymbol declaring) in GetDeclaredTypes(assemblies))
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (type.TypeKind == TypeKind.Class
				&& (SymbolEqualityComparer.Default.Equals(type, declaring) || DerivesFrom(type, declaring)))
			{
				AddImplemented(type);
			}
		}

		return implemented;

		void AddImplemented(INamedTypeSymbol type)
		{
			foreach (INamedTypeSymbol candidate in type.AllInterfaces)
			{
				// The members of a generic interface with type arguments are only created for the few that have the name.
				if (candidate.OriginalDefinition.GetMembers(name).IsEmpty)
				{
					continue;
				}

				foreach (ISymbol interfaceMember in candidate.GetMembers(name))
				{
					if (type.FindImplementationForInterfaceMember(interfaceMember) is ISymbol implementation
						&& positions.TryGetValue(keys.Get(implementation), out int position))
					{
						_ = implemented[position].TryAdd(keys.Get(interfaceMember), interfaceMember.OriginalDefinition);
					}
				}
			}
		}
	}

	/// <summary>
	/// Finds the members that implement an interface member for any class, struct, or interface.
	/// </summary>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="member">The member, which can be one of a class too. Nothing implements that.</param>
	/// <param name="keys">The identities of the members that are already known.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>
	/// The members. One that a class inherits from outside the solution is included, but the interface member itself isn't, even
	/// if it has an implementation that a class uses.
	/// </returns>
	private static async Task<Dictionary<SymbolKey, ISymbol>> FindImplementingMembersAsync(
		LoadedSolution loaded,
		ISymbol member,
		SymbolKeys keys,
		CancellationToken cancellationToken)
	{
		Dictionary<SymbolKey, ISymbol> implementations = [];
		if (member.ContainingType.TypeKind != TypeKind.Interface
			|| !(member.IsAbstract || member.IsVirtual)
			|| !GetExplicitImplementations(member).IsEmpty)
		{
			return implementations;
		}

		SymbolKey requested = keys.Get(member);
		List<(IAssemblySymbol Assembly, INamedTypeSymbol Requested)> assemblies = await FindDependentAssembliesAsync(
			loaded,
			loaded.Solution.GetProject(member.ContainingAssembly, cancellationToken)!,
			member.ContainingType,
			cancellationToken).ConfigureAwait(false);
		foreach ((INamedTypeSymbol type, INamedTypeSymbol declaring) in GetDeclaredTypes(assemblies))
		{
			cancellationToken.ThrowIfCancellationRequested();

			// A type can implement a generic interface several times, with a different member for each list of type arguments.
			foreach (INamedTypeSymbol candidate in type.AllInterfaces)
			{
				if (!SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, declaring))
				{
					continue;
				}

				foreach (ISymbol interfaceMember in candidate.GetMembers(member.Name))
				{
					if (keys.Get(interfaceMember) == requested
						&& type.FindImplementationForInterfaceMember(interfaceMember) is ISymbol implementation
						&& keys.Get(implementation) != requested)
					{
						_ = implementations.TryAdd(keys.Get(implementation), implementation.OriginalDefinition);
					}
				}
			}
		}

		return implementations;
	}

	/// <summary>
	/// Finds the members that override a member or one of those that implement it, at any depth.
	/// </summary>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="member">The member.</param>
	/// <param name="implementations">The members that implement it. All of them that can be overridden have its name.</param>
	/// <param name="keys">The identities of the members that are already known.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The members, including those that the compiler adds to a record.</returns>
	private static async Task<Dictionary<SymbolKey, ISymbol>> FindOverridingMembersAsync(
		LoadedSolution loaded,
		ISymbol member,
		Dictionary<SymbolKey, ISymbol> implementations,
		SymbolKeys keys,
		CancellationToken cancellationToken)
	{
		Dictionary<SymbolKey, ISymbol> overrides = [];
		HashSet<SymbolKey> overridden = [];
		HashSet<ProjectId> projects = [];
		AddOverridden(keys.Get(member), member);
		foreach ((SymbolKey key, ISymbol implementation) in implementations)
		{
			AddOverridden(key, implementation);
		}

		Stack<INamespaceOrTypeSymbol> remaining = [];
		foreach (ProjectId id in projects)
		{
			if (loaded.Solution.GetProject(id) is not Project project
				|| await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false) is not Compilation compilation)
			{
				continue;
			}

			foreach (INamedTypeSymbol type in GetDeclaredTypes(compilation.Assembly, remaining))
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (type.TypeKind != TypeKind.Class)
				{
					continue;
				}

				foreach (ISymbol candidate in type.GetMembers(member.Name))
				{
					if (candidate.IsOverride && Overrides(candidate))
					{
						_ = overrides.TryAdd(keys.Get(candidate), candidate);
					}
				}
			}
		}

		return overrides;

		// A class can override an implementation without having the interface, and its project doesn't have to know the interface
		// either. That makes the project that declares the implementation the one to start from.
		void AddOverridden(SymbolKey key, ISymbol candidate)
		{
			if (!CanBeOverridden(candidate))
			{
				return;
			}

			_ = overridden.Add(key);
			if (loaded.Solution.GetProject(candidate.ContainingAssembly, cancellationToken) is not Project owner)
			{
				projects.UnionWith(loaded.Solution.ProjectIds);
			}
			else if (projects.Add(owner.Id))
			{
				projects.UnionWith(
					loaded.Solution.GetProjectDependencyGraph().GetProjectsThatTransitivelyDependOnThisProject(owner.Id));
			}
		}

		bool Overrides(ISymbol candidate)
		{
			for (ISymbol? current = GetOverriddenMember(candidate); current is not null; current = GetOverriddenMember(current))
			{
				if (overridden.Contains(keys.Get(current)))
				{
					return true;
				}
			}

			return false;
		}
	}

	/// <summary>
	/// Gets the interface members that a member names as the ones that it implements.
	/// </summary>
	/// <param name="member">The member.</param>
	/// <returns>The interface members, or an empty array if the member isn't an explicit implementation.</returns>
	private static ImmutableArray<ISymbol> GetExplicitImplementations(ISymbol member)
	{
		return member switch
		{
			IMethodSymbol method => ImmutableArray<ISymbol>.CastUp(method.ExplicitInterfaceImplementations),
			IPropertySymbol property => ImmutableArray<ISymbol>.CastUp(property.ExplicitInterfaceImplementations),
			IEventSymbol @event => ImmutableArray<ISymbol>.CastUp(@event.ExplicitInterfaceImplementations),
			_ => [],
		};
	}

	/// <summary>
	/// Gets the member that another member overrides.
	/// </summary>
	/// <param name="member">The member.</param>
	/// <returns>The overridden member, or <see langword="null"/> if there is none.</returns>
	private static ISymbol? GetOverriddenMember(ISymbol member)
	{
		return member switch
		{
			IMethodSymbol method => method.OverriddenMethod,
			IPropertySymbol property => property.OverriddenProperty,
			IEventSymbol @event => @event.OverriddenEvent,
			_ => null,
		};
	}

	/// <summary>
	/// Gets the members that are connected to a member through inheritance.
	/// </summary>
	/// <param name="loaded">The solution that contains the member.</param>
	/// <param name="symbol">The member.</param>
	/// <param name="cancellationToken">The token that cancels the lookup.</param>
	/// <returns>
	/// The members that this one implements or overrides, followed by those that implement or override it, or
	/// <see langword="null"/> for a type or a field.
	/// </returns>
	private static async Task<IReadOnlyList<RelatedMembers>?> GetRelatedMembersAsync(
		LoadedSolution loaded,
		ISymbol symbol,
		CancellationToken cancellationToken)
	{
		if (symbol is not (IMethodSymbol or IPropertySymbol or IEventSymbol))
		{
			return null;
		}

		if (symbol is IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor })
		{
			return [];
		}

		SymbolKeys keys = new(loaded, cancellationToken);
		List<ISymbol> chain = [];
		for (ISymbol? current = symbol; current is not null; current = GetOverriddenMember(current))
		{
			chain.Add(current);
		}

		Dictionary<SymbolKey, ISymbol>[] implemented =
			await FindImplementedMembersAsync(loaded, chain, keys, cancellationToken).ConfigureAwait(false);
		Dictionary<SymbolKey, ISymbol> implementations =
			await FindImplementingMembersAsync(loaded, symbol, keys, cancellationToken).ConfigureAwait(false);
		Dictionary<SymbolKey, ISymbol> overrides =
			await FindOverridingMembersAsync(loaded, symbol, implementations, keys, cancellationToken).ConfigureAwait(false);

		// The nearest members come first above the member. There is no such order below it, where many can be equally near.
		List<(string Relation, SymbolKey Member)> related = [];
		for (int i = 0; i < chain.Count; i++)
		{
			if (i > 0)
			{
				related.Add(("Overrides", keys.Get(chain[i])));
			}

			AddInOrder(related, "Implements", implemented[i]);
		}

		AddInOrder(related, "ImplementedBy", implementations);
		AddInOrder(related, "OverriddenBy", overrides);

		return Group(related);
	}

	/// <summary>
	/// Groups members by their relation, the project that declares them, and the source file that their identity needs.
	/// </summary>
	/// <param name="related">The members, in the order to return them in. Repeated ones are left out.</param>
	/// <returns>The groups, in the order of the first member of each.</returns>
	private static IReadOnlyList<RelatedMembers> Group(List<(string Relation, SymbolKey Member)> related)
	{
		if (related.Count == 0)
		{
			return [];
		}

		List<RelatedMembers> groups = [];
		Dictionary<(string Relation, ProjectIdentity? Project, string? SourceFile), List<string>> idsByGroup = [];
		HashSet<(string Relation, SymbolKey Member)> added = [];
		foreach ((string relation, SymbolKey member) in related)
		{
			if (!added.Add((relation, member)))
			{
				continue;
			}

			if (!idsByGroup.TryGetValue((relation, member.Project, member.SourceFile), out List<string>? ids))
			{
				ids = [];
				idsByGroup.Add((relation, member.Project, member.SourceFile), ids);
				groups.Add(new RelatedMembers(relation, member.Project, member.SourceFile, ids));
			}

			ids.Add(member.DocumentationId);
		}

		return groups;
	}

	/// <summary>
	/// Represents what tells a type or a member apart from every other one, in whichever compilation its symbol is from.
	/// </summary>
	/// <param name="Project">
	/// The project that declares the symbol, or <see langword="null"/> if it is declared outside the solution.
	/// </param>
	/// <param name="DocumentationId">The documentation comment ID of the symbol's definition.</param>
	/// <param name="SourceFile">The source file if the symbol is a file-local type or is in one.</param>
	private readonly record struct SymbolKey(ProjectIdentity? Project, string DocumentationId, string? SourceFile);

	/// <summary>
	/// Provides the identities of types and members, and remembers them for as long as a query takes.
	/// </summary>
	/// <remarks>
	/// Projects can have different symbols for the same type or member, because Roslyn gives a project symbols of its own if it
	/// targets another framework than the project that it references. Most queries come across the same few symbols many times.
	/// </remarks>
	private sealed class SymbolKeys
	{
		private readonly CancellationToken _cancellationToken;
		private readonly Dictionary<ISymbol, SymbolKey> _keys = new(SymbolEqualityComparer.Default);
		private readonly LoadedSolution _loaded;

		/// <summary>
		/// Initializes a new <see cref="SymbolKeys"/> instance for a query about a solution.
		/// </summary>
		/// <param name="loaded">The solution.</param>
		/// <param name="cancellationToken">The token that cancels finding the projects of symbols.</param>
		public SymbolKeys(LoadedSolution loaded, CancellationToken cancellationToken)
		{
			_cancellationToken = cancellationToken;
			_loaded = loaded;
		}

		/// <summary>
		/// Gets the identity of a type or a member.
		/// </summary>
		/// <param name="symbol">
		/// The type or the member. If it or the type around it has type arguments, this is the identity of its definition.
		/// </param>
		/// <returns>The identity.</returns>
		public SymbolKey Get(ISymbol symbol)
		{
			ISymbol definition = symbol.OriginalDefinition;
			if (!_keys.TryGetValue(definition, out SymbolKey key))
			{
				key = new SymbolKey(
					_loaded.Solution.GetProject(definition.ContainingAssembly, _cancellationToken) is Project project
						? _loaded.GetIdentity(project)
						: null,
					definition.GetDocumentationCommentId()!,
					GetFileLocalSource(_loaded, definition));
				_keys.Add(definition, key);
			}

			return key;
		}
	}
}
