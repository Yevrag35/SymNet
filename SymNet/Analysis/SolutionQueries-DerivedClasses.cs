using Microsoft.CodeAnalysis;

namespace SymNet.Analysis;

public static partial class SolutionQueries
{
	/// <summary>
	/// Determines whether a class has another class above it, directly or through the classes in between.
	/// </summary>
	/// <remarks>
	/// Only definitions are compared, so the type arguments that a declaration gives to a generic base class make no
	/// difference. Going from definition to definition also keeps the compiler from creating a constructed form of each one.
	/// This doesn't remember the classes that it passes. Most are so close to the root that looking them up takes longer than
	/// going past them again.
	/// </remarks>
	/// <param name="type">The class to start from.</param>
	/// <param name="baseClass">The definition to look for, as the compilation of <paramref name="type"/> sees it.</param>
	/// <returns>
	/// <see langword="true"/> if <paramref name="type"/> derives from <paramref name="baseClass"/>; otherwise,
	/// <see langword="false"/>, which includes when both are the same class.
	/// </returns>
	private static bool DerivesFrom(INamedTypeSymbol type, INamedTypeSymbol baseClass)
	{
		INamedTypeSymbol? current = type.BaseType?.OriginalDefinition;
		while (current is not null)
		{
			if (SymbolEqualityComparer.Default.Equals(current, baseClass))
			{
				return true;
			}

			current = current.BaseType?.OriginalDefinition;
		}

		return false;
	}

	/// <summary>
	/// Finds the classes that derive from a class.
	/// </summary>
	/// <remarks>
	/// <para>
	/// This asks the compiler for the base class of every class in each project that can refer to the requested one. By the
	/// time that a solution is loaded, the compiler already knows all of them.
	/// </para>
	/// <para>
	/// Roslyn's own search for derived classes isn't used, because its results aren't exact. It looks for the name of the
	/// base class in the source, and misses a declaration that uses a global alias from another file. It also treats
	/// assemblies with the same name as the same one. A class in a project that targets several frameworks is then only
	/// returned for one of them, and can be returned for a base class from a framework that it isn't compiled against.
	/// </para>
	/// </remarks>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="owner">The project that declares the class.</param>
	/// <param name="baseClass">The class.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The derived classes, in no particular order.</returns>
	private static async Task<List<ImplementationSummary>> FindDerivedClassesAsync(
		LoadedSolution loaded,
		Project owner,
		INamedTypeSymbol baseClass,
		CancellationToken cancellationToken)
	{
		List<ImplementationSummary> derived = [];
		if (baseClass.IsSealed)
		{
			return derived;
		}

		string metadataName = GetFullMetadataName(baseClass);
		Dictionary<INamedTypeSymbol, TypeSummary?> summaries = new(SymbolEqualityComparer.Default);
		Stack<INamespaceOrTypeSymbol> remaining = [];
		foreach (Project project in loaded.Solution.Projects)
		{
			if (await FindAssemblyAsync(loaded, project, owner, cancellationToken).ConfigureAwait(false) is not IAssemblySymbol assembly
				|| await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false) is not Compilation compilation)
			{
				continue;
			}

			// When a project targets another framework than the project it references, Roslyn can give it symbols of its own for
			// the types in that reference. Within one compilation, a type always has the same symbol.
			INamedTypeSymbol? requested = project.Id == owner.Id ? baseClass : assembly.GetTypeByMetadataName(metadataName);
			if (requested is null)
			{
				continue;
			}

			remaining.Push(compilation.Assembly.GlobalNamespace);
			while (remaining.TryPop(out INamespaceOrTypeSymbol? container))
			{
				cancellationToken.ThrowIfCancellationRequested();
				foreach (INamedTypeSymbol type in container.GetTypeMembers())
				{
					remaining.Push(type);
					if (type.TypeKind == TypeKind.Class && DerivesFrom(type, requested))
					{
						AddDerived(type, type.BaseType!.OriginalDefinition, requested);
					}
				}

				if (container is INamespaceSymbol @namespace)
				{
					foreach (INamespaceSymbol nested in @namespace.GetNamespaceMembers())
					{
						remaining.Push(nested);
					}
				}
			}
		}

		return derived;

		void AddDerived(INamedTypeSymbol type, INamedTypeSymbol parent, INamedTypeSymbol requested)
		{
			if (GetSummary(type) is TypeSummary summary)
			{
				bool isDirect = SymbolEqualityComparer.Default.Equals(parent, requested);

				derived.Add(new ImplementationSummary(
					summary,
					isDirect,
					!isDirect && GetSummary(parent) is TypeSummary parentSummary ? [parentSummary] : []));
			}
		}

		// The base class of an indirect descendant is a descendant too, so its summary is usually needed several times.
		TypeSummary? GetSummary(INamedTypeSymbol definition)
		{
			ref TypeSummary? summary = ref CollectionsMarshal.GetValueRefOrAddDefault(summaries, definition, out _);

			return summary ??= TrySummarize(loaded, definition, cancellationToken);
		}
	}

	/// <summary>
	/// Gets the name that an assembly finds a type by.
	/// </summary>
	/// <param name="type">The type.</param>
	/// <returns>
	/// The name in metadata, with the namespace and the containing types, such as <c>Contracts.Base`1+Part</c>.
	/// </returns>
	private static string GetFullMetadataName(INamedTypeSymbol type)
	{
		string name = type.MetadataName;
		while (type.ContainingType is INamedTypeSymbol outer)
		{
			name = $"{outer.MetadataName}+{name}";
			type = outer;
		}

		return type.ContainingNamespace.IsGlobalNamespace
			? name
			: $"{type.ContainingNamespace.ToDisplayString(s_typeFormat)}.{name}";
	}
}
