using System.Collections.Immutable;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SymNet.Analysis;

public static partial class SolutionQueries
{
	/// <summary>
	/// Gets the compilations of a project and of all projects that it refers to, directly or through others.
	/// </summary>
	/// <param name="solution">The solution.</param>
	/// <param name="project">The project.</param>
	/// <param name="cancellationToken">The token that cancels compiling, which loading the solution has normally done already.</param>
	/// <returns>The compilations by the project that each is from.</returns>
	private static async Task<Dictionary<ProjectId, CSharpCompilation>> GetReferencedCompilationsAsync(
		Solution solution,
		Project project,
		CancellationToken cancellationToken)
	{
		Dictionary<ProjectId, CSharpCompilation> compilations = [];
		await AddAsync(project).ConfigureAwait(false);
		foreach (ProjectId id in solution.GetProjectDependencyGraph().GetProjectsThatThisProjectTransitivelyDependsOn(project.Id))
		{
			await AddAsync(solution.GetProject(id)!).ConfigureAwait(false);
		}

		return compilations;

		async Task AddAsync(Project referenced)
		{
			if (await referenced.GetCompilationAsync(cancellationToken).ConfigureAwait(false) is CSharpCompilation compilation)
			{
				compilations.Add(referenced.Id, compilation);
			}
		}
	}

	/// <summary>
	/// Provides the documentation that the comments of one answer inherit.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A source is expanded as the type or the member that the hierarchy has, with its type arguments. For a class that derives from
	/// <c>Box&lt;int&gt;</c>, that is <c>Box&lt;int&gt;</c> and not its definition. So what <c>Box&lt;T&gt;</c> itself derives from
	/// has the right type arguments too, however many types are in between.
	/// </para>
	/// <para>
	/// Each comment is only put together after every comment that it inherits from is finished. Which one is next is on a stack of its
	/// own, and not on that of the thread, so any number of comments can inherit from each other in a row. Everything that is finished
	/// is kept and used again, so referring to the same source twice is neither a problem nor slow.
	/// </para>
	/// <para>
	/// The path has each type and member that is being expanded, and only those close a cycle. What a comment of a cycle inherits
	/// depends on which one of them was needed first, because that is where the cycle is cut off. So only the first one is finished then,
	/// as if the question had been about it. The others are only used for that one, and start again when something outside of the cycle
	/// needs them. This finds the cycles in the way that Tarjan's algorithm does.
	/// </para>
	/// <para>
	/// Each comment that was asked about has an <see cref="ExpansionBudget"/>, and inherits nothing at all if that isn't enough. What
	/// has to be paid is the same in any order: without a cycle, the same comments are finished for the same costs, and with one,
	/// everything from there on happens in an order that is always the same.
	/// </para>
	/// </remarks>
	private sealed class InheritanceResolver
	{
		private readonly CancellationToken _cancellationToken;
		private readonly Dictionary<ProjectId, CSharpCompilation> _compilations;
		private readonly CrefResolver _crefs;

		// IBox<string> and IBox<string?> have different texts, and which one is needed first depends on the order.
		private readonly Dictionary<ISymbol, InheritableComment> _finished = new(SymbolEqualityComparer.IncludeNullability);
		private readonly HashSet<ISymbol> _hidden = new(SymbolEqualityComparer.Default);
		private readonly IncludeLocator _includes;
		private readonly SymbolKeys _keys;
		private readonly Solution _solution;

		// The number of each type and member that is being expanded, in the order that they were started in.
		private readonly Dictionary<SymbolKey, int> _path = [];

		// The comments that are cut off at one on the path, in the order that they were finished in, and the lowest number of those.
		private readonly List<ISymbol> _cutOff = [];
		private Dictionary<ISymbol, (InheritableComment Comment, int Lowest)>? _provisional;
		private Dictionary<SymbolKey, Cycle>? _cycles;

		// The types and members whose comments were read since a cycle was found. Without one, no comment is read again.
		private HashSet<ISymbol>? _read;

		// Whether each path selects anything of a comment that is a side of a disagreement. Every comment below it asks that again.
		private Dictionary<(string Path, XElement Content), bool>? _concernedPaths;
		private ExpansionBudget _budget = new();
		private bool _isOrdered;
		private int _started;

		/// <summary>
		/// Initializes a new <see cref="InheritanceResolver"/> instance for an answer.
		/// </summary>
		/// <param name="solution">The solution.</param>
		/// <param name="compilations">The compilations of every project that can declare something to inherit from.</param>
		/// <param name="keys">The identities of the symbols that the query knows.</param>
		/// <param name="crefs">What finds out what the crefs in inherited comments refer to.</param>
		/// <param name="includes">What finds the includes that failed in inherited comments.</param>
		/// <param name="cancellationToken">The token that cancels the query.</param>
		public InheritanceResolver(
			Solution solution,
			Dictionary<ProjectId, CSharpCompilation> compilations,
			SymbolKeys keys,
			CrefResolver crefs,
			IncludeLocator includes,
			CancellationToken cancellationToken)
		{
			_cancellationToken = cancellationToken;
			_compilations = compilations;
			_crefs = crefs;
			_includes = includes;
			_keys = keys;
			_solution = solution;
		}

		/// <summary>
		/// Determines whether a type or a member derives from, overrides, or implements anything that it could inherit from.
		/// </summary>
		/// <param name="symbol">The type or the member.</param>
		/// <param name="cancellationToken">The token that cancels the query.</param>
		/// <returns>
		/// <see langword="true"/> if it does, whether that has documentation or not; otherwise, <see langword="false"/>.
		/// </returns>
		public static bool HasSource(ISymbol symbol, CancellationToken cancellationToken)
		{
			foreach (OneOrListOf<ISymbol> rank in GetRanks(symbol, cancellationToken))
			{
				if (rank.Count > 0)
				{
					return true;
				}
			}

			return false;
		}

		/// <summary>
		/// Adds what the comment of a type or a member inherits to it.
		/// </summary>
		/// <param name="symbol">The definition of the type or the member, which can be an extension block.</param>
		/// <param name="compilation">The compilation that declares it.</param>
		/// <param name="content">
		/// The comment, whose crefs are resolved. Each element that stands for inherited documentation is replaced by that, or removed
		/// if there is none.
		/// </param>
		/// <param name="isImplicit">
		/// Whether <paramref name="content"/> only stands for the comment that the member doesn't have.
		/// </param>
		/// <returns>
		/// The comment, with the problems and conflicts that came up, and what it doesn't inherit. Its elements aren't
		/// <paramref name="content"/> if it inherits nothing because that would take too much.
		/// </returns>
		public InheritableComment Expand(ISymbol symbol, CSharpCompilation compilation, XElement content, bool isImplicit)
		{
			InheritableComment comment = new() { Content = content, IsImplicit = isImplicit };
			SymbolKey key = _keys.Get(symbol);
			DocumentationInheritance.IdentifySections(content, key);
			if (DocumentationInheritance.FindInheritdocs(content) is not List<XElement> inheritdocs)
			{
				return comment;
			}

			Inheritor requested = new()
			{
				Comment = comment,
				Compilation = compilation,
				Content = content,
				Inheritdocs = inheritdocs,
				IsImplicit = isImplicit,
				IsRequested = true,
				Key = key,
				Symbol = symbol,
			};
			_budget = new ExpansionBudget();
			this.ExpandAll(requested);

			return _budget.IsExhausted ? this.GiveUp(requested) : comment;
		}

		/// <summary>
		/// Finds the names that are different in two lists.
		/// </summary>
		/// <typeparam name="T">The type of the symbols that have the names.</typeparam>
		/// <param name="source">The parameters or type parameters of the member to inherit from.</param>
		/// <param name="inheriting">Those of the member that inherits, in the same order.</param>
		/// <returns>The new names by the old ones, or <see langword="null"/> if all of them are the same.</returns>
		private static Dictionary<string, string>? CompareNames<T>(ImmutableArray<T> source, ImmutableArray<T> inheriting)
			where T : ISymbol
		{
			Dictionary<string, string>? names = null;
			for (int i = 0; i < source.Length && i < inheriting.Length; i++)
			{
				if (source[i].Name != inheriting[i].Name)
				{
					names ??= new Dictionary<string, string>(StringComparer.Ordinal);
					_ = names.TryAdd(source[i].Name, inheriting[i].Name);
				}
			}

			return names;
		}

		/// <summary>
		/// Describes what an ambiguous cref can mean.
		/// </summary>
		/// <param name="candidates">The types or members.</param>
		/// <returns>Their documentation IDs, with what else an identity needs.</returns>
		private static string DescribeCandidates(IReadOnlyList<ReferenceCandidate> candidates)
		{
			string[] descriptions = new string[candidates.Count];
			for (int i = 0; i < descriptions.Length; i++)
			{
				descriptions[i] = candidates[i].Id is SymbolIdentity id
					? $"{id.DocumentationId} in {id.SourceFile ?? id.Project.ToString()}"
					: candidates[i].DocumentationId!;
			}

			return string.Join(", ", descriptions);
		}

		/// <summary>
		/// Finds the constructor of a type that has the same parameter types as another constructor.
		/// </summary>
		/// <param name="type">The type.</param>
		/// <param name="constructor">The constructor of a derived class.</param>
		/// <returns>The constructor, or <see langword="null"/> if the type has none like that.</returns>
		private static IMethodSymbol? FindConstructor(INamedTypeSymbol type, IMethodSymbol constructor)
		{
			foreach (IMethodSymbol candidate in type.InstanceConstructors)
			{
				bool isSame = candidate.Parameters.Length == constructor.Parameters.Length;
				for (int i = 0; isSame && i < candidate.Parameters.Length; i++)
				{
					isSame = candidate.Parameters[i].RefKind == constructor.Parameters[i].RefKind
						&& SymbolEqualityComparer.Default.Equals(candidate.Parameters[i].Type, constructor.Parameters[i].Type);
				}

				if (isSame)
				{
					return candidate;
				}
			}

			return null;
		}

		/// <summary>
		/// Gets the base class of a type, if it says anything about that type.
		/// </summary>
		/// <param name="type">The type.</param>
		/// <returns>
		/// The base class, or <see langword="null"/> if there is none or every type of the same kind has it, such as
		/// <see cref="object"/>.
		/// </returns>
		private static INamedTypeSymbol? GetBaseClass(INamedTypeSymbol type)
		{
			return type.BaseType is INamedTypeSymbol
			{
				SpecialType: not (SpecialType.System_Object
					or SpecialType.System_ValueType
					or SpecialType.System_Enum
					or SpecialType.System_Delegate
					or SpecialType.System_MulticastDelegate)
			} baseClass ? baseClass : null;
		}

		/// <summary>
		/// Gets the interface members that a member implements without naming them.
		/// </summary>
		/// <remarks>
		/// Only the interfaces of the type that declares the member count. A derived class can use the member for other interfaces, but
		/// that says nothing about the member itself.
		/// </remarks>
		/// <param name="member">The member.</param>
		/// <returns>The interface members, in no particular order.</returns>
		private static OneOrListOf<ISymbol> GetImplementedMembers(ISymbol member)
		{
			OneOrListOf<ISymbol> implemented = default;
			INamedTypeSymbol type = member.ContainingType;
			if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct))
			{
				return implemented;
			}

			foreach (INamedTypeSymbol candidate in type.AllInterfaces)
			{
				// The members of a generic interface with type arguments are only created for the few that have the name.
				if (candidate.OriginalDefinition.GetMembers(member.Name).IsEmpty)
				{
					continue;
				}

				foreach (ISymbol interfaceMember in candidate.GetMembers(member.Name))
				{
					if (type.FindImplementationForInterfaceMember(interfaceMember) is ISymbol implementation
						&& SymbolEqualityComparer.Default.Equals(implementation.OriginalDefinition, member.OriginalDefinition))
					{
						implemented = implemented.Add(interfaceMember);
					}
				}
			}

			return implemented;
		}

		/// <summary>
		/// Gets the interfaces of a type that say something about it.
		/// </summary>
		/// <param name="type">The type.</param>
		/// <returns>
		/// The interfaces, in no particular order. They don't include those that every type of the same kind has, such as the one that
		/// the compiler adds to a record.
		/// </returns>
		private static OneOrListOf<ISymbol> GetInterfaces(INamedTypeSymbol type)
		{
			OneOrListOf<ISymbol> interfaces = default;
			if (type.TypeKind is TypeKind.Enum or TypeKind.Delegate)
			{
				return interfaces;
			}

			foreach (INamedTypeSymbol candidate in type.AllInterfaces)
			{
				bool isAdded = type.IsRecord
					&& candidate is { Name: "IEquatable", TypeArguments: [ITypeSymbol argument], ContainingNamespace.Name: "System" }
					&& SymbolEqualityComparer.Default.Equals(argument, type);
				if (!isAdded)
				{
					interfaces = interfaces.Add(candidate);
				}
			}

			return interfaces;
		}

		/// <summary>
		/// Gets what the source of a comment would need for an element of the comment to add anything.
		/// </summary>
		/// <param name="inheritor">The comment that has the element.</param>
		/// <param name="inheritdoc">The element, which is still in its comment.</param>
		/// <param name="inherited">What the element stands for.</param>
		/// <param name="isExplained">Whether a problem or a conflict of the source can be the reason that this is nothing.</param>
		/// <returns>
		/// The rest of a sentence about the documentation of the source, or <see langword="null"/> if there is nothing to report.
		/// </returns>
		private static string? GetMissing(Inheritor inheritor, XElement inheritdoc, XElement inherited, bool isExplained)
		{
			return inheritor.IsRequested && !isExplained && !DocumentationInheritance.HasDocumentation(inherited)
				? DocumentationInheritance.DescribeMissing(inheritdoc)
				: null;
		}

		/// <summary>
		/// Gets the names of the parameters that the comment of a type or a member can describe.
		/// </summary>
		/// <param name="symbol">The type or the member.</param>
		/// <param name="cancellationToken">The token that cancels the query.</param>
		/// <returns>The names.</returns>
		private static string[] GetParameterNames(ISymbol symbol, CancellationToken cancellationToken)
		{
			ImmutableArray<IParameterSymbol> parameters = GetParameters(symbol);
			if (symbol is INamedTypeSymbol type)
			{
				if (type is { TypeKind: TypeKind.Extension, ExtensionParameter: IParameterSymbol receiver })
				{
					return [receiver.Name];
				}

				parameters = type.DelegateInvokeMethod?.Parameters ?? [];
				foreach (IMethodSymbol constructor in type.InstanceConstructors)
				{
					if (IsPrimaryConstructor(constructor, cancellationToken))
					{
						parameters = constructor.Parameters;
					}
				}
			}

			string[] names = new string[parameters.Length];
			for (int i = 0; i < names.Length; i++)
			{
				names[i] = parameters[i].Name;
			}

			return names;
		}

		/// <summary>
		/// Gets the parameters of a member.
		/// </summary>
		/// <param name="symbol">The member, or a type, which has none.</param>
		/// <returns>The parameters.</returns>
		private static ImmutableArray<IParameterSymbol> GetParameters(ISymbol symbol)
		{
			return (symbol as IMethodSymbol)?.Parameters ?? (symbol as IPropertySymbol)?.Parameters ?? [];
		}

		/// <summary>
		/// Gets what a type or a member can inherit from, from what is nearest to what is used last.
		/// </summary>
		/// <param name="symbol">The type or the member, with its type arguments.</param>
		/// <param name="cancellationToken">The token that cancels the query.</param>
		/// <returns>
		/// The types or members for each rank. Nothing orders those of the same rank, and Roslyn's order for them isn't always the
		/// same.
		/// </returns>
		private static IEnumerable<OneOrListOf<ISymbol>> GetRanks(ISymbol symbol, CancellationToken cancellationToken)
		{
			INamedTypeSymbol? type = symbol as INamedTypeSymbol;
			if (symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor)
			{
				for (INamedTypeSymbol? current = GetBaseClass(symbol.ContainingType);
					current is not null;
					current = GetBaseClass(current))
				{
					if (FindConstructor(current, constructor) is IMethodSymbol candidate)
					{
						yield return default(OneOrListOf<ISymbol>).Add(candidate);
					}
				}

				// The comment is in front of the type, so it stands for what the type inherits too.
				type = IsPrimaryConstructor(constructor, cancellationToken) ? symbol.ContainingType : null;
			}

			if (type is not null)
			{
				for (INamedTypeSymbol? current = GetBaseClass(type); current is not null; current = GetBaseClass(current))
				{
					yield return default(OneOrListOf<ISymbol>).Add(current);
				}

				yield return GetInterfaces(type);
			}
			else if (symbol is IMethodSymbol { MethodKind: not MethodKind.Constructor } or IPropertySymbol or IEventSymbol)
			{
				if (GetOverriddenMember(symbol) is ISymbol overridden)
				{
					yield return default(OneOrListOf<ISymbol>).Add(overridden);
				}

				OneOrListOf<ISymbol> named = default;
				foreach (ISymbol interfaceMember in GetExplicitImplementations(symbol))
				{
					named = named.Add(interfaceMember);
				}

				yield return named;
				yield return GetImplementedMembers(symbol);
			}
		}

		/// <summary>
		/// Gets the names to change if a comment inherits from what its type or member derives from, overrides, or implements.
		/// </summary>
		/// <param name="inheriting">The type or the member that inherits.</param>
		/// <param name="source">What it inherits from, whose comment already has the type arguments.</param>
		/// <param name="cancellationToken">The token that cancels the query.</param>
		/// <returns>The names.</returns>
		private static DocumentationInheritance.NameChanges GetRelatedNames(
			ISymbol inheriting,
			ISymbol source,
			CancellationToken cancellationToken)
		{
			if (source is INamedTypeSymbol)
			{
				return new DocumentationInheritance.NameChanges
				{
					KnownParameters = GetParameterNames(inheriting, cancellationToken),
					KnownTypeParameters = GetTypeParameterNames(inheriting, cancellationToken),
				};
			}

			return new DocumentationInheritance.NameChanges
			{
				Parameters = CompareNames(GetParameters(source), GetParameters(inheriting)),
				TypeParameters = CompareNames(
					(source as IMethodSymbol)?.TypeParameters ?? [],
					(inheriting as IMethodSymbol)?.TypeParameters ?? []),
			};
		}

		/// <summary>
		/// Gets what the type parameters around a type or a member stand for.
		/// </summary>
		/// <param name="symbol">The type or the member.</param>
		/// <returns>
		/// The type arguments by the names of the type parameters, or <see langword="null"/> if <paramref name="symbol"/> is a
		/// definition.
		/// </returns>
		private static Dictionary<string, DocumentationInheritance.TypeArgument>? GetTypeArguments(ISymbol symbol)
		{
			if (SymbolEqualityComparer.Default.Equals(symbol, symbol.OriginalDefinition))
			{
				return null;
			}

			Dictionary<string, DocumentationInheritance.TypeArgument> arguments = new(StringComparer.Ordinal);
			ImmutableArray<ITypeParameterSymbol> hiding = (symbol as IMethodSymbol)?.TypeParameters ?? [];
			INamedTypeSymbol? type = symbol as INamedTypeSymbol ?? symbol.ContainingType;
			for (; type is not null; type = type.ContainingType)
			{
				for (int i = 0; i < type.TypeParameters.Length; i++)
				{
					string name = type.TypeParameters[i].Name;
					bool isHidden = false;
					foreach (ITypeParameterSymbol inner in hiding)
					{
						isHidden |= inner.Name == name;
					}

					if (!isHidden)
					{
						_ = arguments.TryAdd(name, new DocumentationInheritance.TypeArgument(type.TypeArguments[i]));
					}
				}
			}

			return arguments;
		}

		/// <summary>
		/// Gets the names of the type parameters that the comment of a type or a member can describe.
		/// </summary>
		/// <param name="symbol">The type or the member.</param>
		/// <param name="cancellationToken">The token that cancels the query.</param>
		/// <returns>The names, which for a type with type arguments are those of the type parameters among them.</returns>
		private static List<string> GetTypeParameterNames(ISymbol symbol, CancellationToken cancellationToken)
		{
			symbol = IsPrimaryConstructor(symbol, cancellationToken) ? symbol.ContainingType : symbol;
			ImmutableArray<ITypeSymbol> arguments =
				(symbol as INamedTypeSymbol)?.TypeArguments ?? (symbol as IMethodSymbol)?.TypeArguments ?? [];
			List<string> names = [];
			foreach (ITypeSymbol argument in arguments)
			{
				if (argument is ITypeParameterSymbol)
				{
					names.Add(argument.Name);
				}
			}

			return names;
		}

		/// <summary>
		/// Determines whether a symbol is a constructor whose comment is that of its type.
		/// </summary>
		/// <param name="symbol">The symbol.</param>
		/// <param name="cancellationToken">The token that cancels the query.</param>
		/// <returns><see langword="true"/> if it is a primary constructor; otherwise, <see langword="false"/>.</returns>
		private static bool IsPrimaryConstructor(ISymbol symbol, CancellationToken cancellationToken)
		{
			return symbol is IMethodSymbol { MethodKind: MethodKind.Constructor, DeclaringSyntaxReferences: [SyntaxReference reference] }
				&& reference.GetSyntax(cancellationToken) is TypeDeclarationSyntax;
		}

		/// <summary>
		/// Adds the conflicts of a source to those of a comment that inherits from it.
		/// </summary>
		/// <param name="comment">The comment that inherits.</param>
		/// <param name="inheritdoc">The element of the comment that stands for what the source says.</param>
		/// <param name="source">The comment that it inherits from.</param>
		/// <param name="names">The names to change.</param>
		/// <returns>
		/// <see langword="true"/> if there are any that <paramref name="inheritdoc"/> is about; otherwise, <see langword="false"/>.
		/// </returns>
		private bool AddConflicts(
			InheritableComment comment,
			XElement inheritdoc,
			InheritableComment source,
			DocumentationInheritance.NameChanges names)
		{
			if (source.Conflicts is not List<(CrefTarget Source, XElement Content)> sides)
			{
				return false;
			}

			bool isConcerned = false;
			for (int i = 0; i < sides.Count && !isConcerned; i++)
			{
				isConcerned = this.IsConcerned(inheritdoc, sides[i].Content, names);
			}

			// If only one side has what the element stands for, that is what they disagree about, so this needs all of them.
			if (!isConcerned || !_budget.TrySpendEntries(sides.Count))
			{
				return isConcerned;
			}

			bool isChanged = false;
			for (int i = 0; i < sides.Count && !isChanged; i++)
			{
				isChanged = names.IsChanged(sides[i].Content);
			}

			if (!isChanged)
			{
				comment.AddConflicts(sides, _budget);

				return true;
			}

			foreach ((CrefTarget candidate, XElement content) in sides)
			{
				if (DocumentationInheritance.Rename(content, names, _budget) is XElement renamed)
				{
					comment.AddConflict(candidate, renamed, _budget);
				}
			}

			return true;
		}

		/// <summary>
		/// Adds the problem that a comment would be too large with what an element stands for.
		/// </summary>
		/// <param name="inheritor">The comment that has the element.</param>
		/// <param name="inheritdoc">The element.</param>
		private void AddExcess(Inheritor inheritor, XElement inheritdoc)
		{
			inheritor.Comment.AddExcess(
				this.DescribeProblem(
					inheritor,
					$"the comment would be larger than {DocumentationLimits.MAX_COMMENT_SIZE} characters, where each element, attribute, and "
						+ $"text counts as {DocumentationLimits.NODE_COST} more."),
				(inheritor.Key, inheritor.Inheritdocs.IndexOf(inheritdoc)));
		}

		/// <summary>
		/// Adds the problem that explains why an element of a comment has nothing to be replaced with.
		/// </summary>
		/// <param name="inheritor">The comment that has the element.</param>
		/// <param name="inheritdoc">The element.</param>
		/// <param name="replacement">What was to replace it, which returned nothing.</param>
		private void AddFailure(Inheritor inheritor, XElement inheritdoc, in DocumentationInheritance.Replacement replacement)
		{
			if (replacement.IsTooLarge)
			{
				this.AddExcess(inheritor, inheritdoc);
			}
			else if (!_budget.IsExhausted)
			{
				string path = inheritdoc.Attribute("path")!.Value;
				this.AddProblem(inheritor, $"its path '{path}' isn't an XPath expression that selects elements or text.");
			}
		}

		/// <summary>
		/// Adds a problem that explains why an element of a comment adds nothing.
		/// </summary>
		/// <param name="inheritor">The comment that has the element.</param>
		/// <param name="reason">The rest of the sentence after the word because.</param>
		private void AddProblem(Inheritor inheritor, string reason)
		{
			inheritor.Comment.AddProblem(this.DescribeProblem(inheritor, reason));
		}

		/// <summary>
		/// Adds the problem that the cref of an element doesn't say what to inherit from, if that is the case.
		/// </summary>
		/// <param name="inheritor">The comment that has the element.</param>
		/// <param name="cref">The attribute of the element that names the type or the member.</param>
		/// <returns>The type or the member, or <see langword="null"/> if there was a problem to add.</returns>
		private CrefTarget? CheckCref(Inheritor inheritor, XAttribute cref)
		{
			if (cref.Annotation<CrefTarget>() is not CrefTarget target)
			{
				this.AddProblem(inheritor, $"its cref '{CrefResolver.GetWrittenText(cref)}' doesn't refer to a type or a member.");

				return null;
			}

			if (target.IsAmbiguous)
			{
				this.AddProblem(inheritor, $"its cref is ambiguous. It can mean {DescribeCandidates(target.Candidates)}.");

				return null;
			}

			return target;
		}

		/// <summary>
		/// Finds the comments that a comment inherits from if it doesn't name one.
		/// </summary>
		/// <param name="inheritor">
		/// The comment that inherits, which the problems of the others are added to. It gets those of the nearest rank that have
		/// documentation, in an order that is always the same. An interface that another one of them inherits from isn't included.
		/// </param>
		private void ChooseSources(Inheritor inheritor)
		{
			inheritor.Sources = [];
			foreach (List<(ISymbol Symbol, InheritableComment? Comment)> rank in inheritor.Ranks)
			{
				List<(ISymbol Symbol, InheritableComment Comment)> sources = new(rank.Count);
				foreach ((ISymbol symbol, InheritableComment? comment) in rank)
				{
					if (comment is not null)
					{
						sources.Add((symbol, comment));
					}
					else if (!inheritor.IsImplicit)
					{
						this.AddProblem(inheritor, $"the documentation of {this.Describe(symbol)} depends on it in turn.");
						inheritor.IsExplained = true;
					}
				}

				if (sources.Count > 1)
				{
					this.RemoveHidden(sources);
				}

				if (sources.Count > 1)
				{
					sources.Sort((x, y) => this.CompareSources(x.Symbol, y.Symbol));
				}

				foreach ((_, InheritableComment comment) in sources)
				{
					inheritor.Comment.AddProblems(comment);
					inheritor.IsExplained |= comment.HasProblems;
				}

				_ = sources.RemoveAll(static source => !source.Comment.IsDocumented);
				if (sources.Count > 0)
				{
					inheritor.Sources = sources;

					return;
				}
			}
		}

		/// <summary>
		/// Compares two sources by what tells them apart, which doesn't depend on how the solution was loaded.
		/// </summary>
		/// <param name="x">The first source.</param>
		/// <param name="y">The second source.</param>
		/// <returns>A negative number if the first one comes first, a positive number if it comes last, or zero.</returns>
		private int CompareSources(ISymbol x, ISymbol y)
		{
			SymbolKey xKey = _keys.Get(x);
			SymbolKey yKey = _keys.Get(y);
			int result = string.CompareOrdinal(xKey.DocumentationId, yKey.DocumentationId);
			if (result == 0)
			{
				result = string.CompareOrdinal(xKey.Project?.ToString(), yKey.Project?.ToString());
			}

			if (result == 0)
			{
				result = string.CompareOrdinal(xKey.SourceFile, yKey.SourceFile);
			}

			// What is left are the type arguments, because a type can have the same interface several times.
			return result != 0 ? result : TypeNames.CompareArguments(x, y);
		}

		/// <summary>
		/// Gets the name of a type or a member for a message.
		/// </summary>
		/// <param name="symbol">The type or the member, which isn't an extension block.</param>
		/// <returns>The name with its namespace and the types of its parameters.</returns>
		private string Describe(ISymbol symbol)
		{
			return _crefs.GetTarget(symbol).FullName;
		}

		/// <summary>
		/// Creates the message that explains why an element of a comment adds nothing.
		/// </summary>
		/// <param name="inheritor">The comment that has the element.</param>
		/// <param name="reason">The rest of the sentence after the word because.</param>
		/// <returns>The message.</returns>
		private string DescribeProblem(Inheritor inheritor, string reason)
		{
			return $"The inheritdoc in the comment of {_crefs.DescribeOwner(inheritor.Symbol)} adds nothing, because {reason}";
		}

		/// <summary>
		/// Finishes a comment after everything that it inherits from, or stops as soon as the budget is exhausted.
		/// </summary>
		/// <param name="requested">The comment that the question is about.</param>
		private void ExpandAll(Inheritor requested)
		{
			Stack<Inheritor> unfinished = [];
			this.Start(requested, unfinished);
			while (!_budget.IsExhausted && unfinished.TryPeek(out Inheritor? inheritor))
			{
				if (inheritor.Needed!.MoveNext())
				{
					ISymbol source = inheritor.Needed.Current;
					if (this.TryGetSource(inheritor, source, out InheritableComment? found))
					{
						if (found is null && !_isOrdered)
						{
							this.StartAgain(requested, unfinished);

							continue;
						}
					}
					else if (this.ReadSource(source, inheritor.Compilation, out found) is Inheritor next)
					{
						this.Start(next, unfinished);
					}

					inheritor.Found = found;

					continue;
				}

				this.ReplaceInheritdocs(inheritor);
				this.Finish(inheritor);
				_ = unfinished.Pop();
				if (unfinished.TryPeek(out Inheritor? waiting))
				{
					waiting.Found = inheritor.Comment;
					waiting.Lowest = Math.Min(waiting.Lowest, inheritor.Lowest);
				}
			}
		}

		/// <summary>
		/// Finds the types and members whose comments have to be finished before a comment that inherits from them.
		/// </summary>
		/// <remarks>
		/// The caller sets <see cref="Inheritor.Found"/> before it asks for the next one. Which ones are needed depends on that, because a
		/// comment only inherits from the nearest rank that has any documentation.
		/// </remarks>
		/// <param name="inheritor">The comment that inherits, which gets the comments to inherit from.</param>
		/// <returns>The types and members in the order that the comment asks for them.</returns>
		private IEnumerator<ISymbol> FindSources(Inheritor inheritor)
		{
			bool isHierarchyKnown = false;
			foreach (XElement inheritdoc in inheritor.Inheritdocs)
			{
				if (inheritdoc.Attribute("cref") is XAttribute cref)
				{
					if (cref.Annotation<CrefTarget>() is CrefTarget { IsAmbiguous: false } target)
					{
						inheritdoc.RemoveAnnotations<InheritableComment>();
						yield return target.Symbol;
						if (inheritor.Found is InheritableComment source)
						{
							inheritdoc.AddAnnotation(source);
						}
					}

					continue;
				}

				if (isHierarchyKnown)
				{
					continue;
				}

				isHierarchyKnown = true;
				foreach (OneOrListOf<ISymbol> rank in GetRanks(inheritor.Symbol, _cancellationToken))
				{
					bool isDocumented = false;
					List<(ISymbol Symbol, InheritableComment? Comment)>? sources = null;
					foreach (ISymbol symbol in _isOrdered ? this.Order(rank) : rank)
					{
						yield return symbol;
						if (inheritor.Found is null or { IsDocumented: true } or { HasProblems: true })
						{
							sources ??= new List<(ISymbol Symbol, InheritableComment? Comment)>(rank.Count);
							sources.Add((symbol, inheritor.Found));
							isDocumented |= inheritor.Found is { IsDocumented: true };
						}
					}

					if (sources is not null)
					{
						inheritor.Ranks = inheritor.Ranks.Add(sources);
					}

					if (isDocumented)
					{
						break;
					}
				}
			}
		}

		/// <summary>
		/// Ends the expansion of a comment that has everything that it inherits.
		/// </summary>
		/// <param name="inheritor">The comment.</param>
		private void Finish(Inheritor inheritor)
		{
			InheritableComment comment = inheritor.Comment;
			if (!inheritor.IsRequested)
			{
				comment.Complete(inheritor.Content, inheritor.MissingIncludes);
			}

			_ = _path.Remove(inheritor.Key);
			if (inheritor.Cycle is not null)
			{
				inheritor.Cycle.Expanding--;
			}

			if (inheritor.Lowest < inheritor.Number)
			{
				_provisional ??= new Dictionary<ISymbol, (InheritableComment Comment, int Lowest)>(SymbolEqualityComparer.IncludeNullability);
				_provisional.Add(inheritor.Symbol, (comment, inheritor.Lowest));
				_cutOff.Add(inheritor.Symbol);

				return;
			}

			if (_cutOff.Count > inheritor.FirstCutOff)
			{
				// A cycle was cut off at this comment, so every comment since then is only right for this one.
				comment.Cycle = inheritor.Cycle ?? new Cycle();
				_cycles ??= [];
				_cycles[inheritor.Key] = comment.Cycle;
				foreach (ISymbol symbol in this.RemoveCutOff(inheritor.FirstCutOff))
				{
					_cycles[_keys.Get(symbol)] = comment.Cycle;
				}
			}

			if (!inheritor.IsRequested)
			{
				_finished[inheritor.Symbol] = comment;
			}
		}

		/// <summary>
		/// Gets the result for a comment whose budget is exhausted.
		/// </summary>
		/// <remarks>
		/// What is finished by then depends on the order, so none of it can be used, for this comment or for another one of the answer.
		/// </remarks>
		/// <param name="requested">The comment that the question is about, which can already have a part of what it inherits.</param>
		/// <returns>
		/// The comment as its author wrote it, without anything that it inherits. What is wrong with its own elements is still a problem.
		/// </returns>
		private InheritableComment GiveUp(Inheritor requested)
		{
			_finished.Clear();
			_path.Clear();
			_cutOff.Clear();
			_provisional = null;
			_cycles = null;
			_read = null;
			_concernedPaths = null;
			XElement content = new(requested.Content.Name);
			if (!requested.IsImplicit)
			{
				DocumentationComment documentation = GetDocumentationComment(requested.Symbol, _cancellationToken);
				content = documentation.Content!;
				_ = _includes.Locate(requested.Compilation, documentation);
				_crefs.Resolve(requested.Compilation, requested.Symbol, content);
			}

			InheritableComment comment = new() { Content = content, IsImplicit = requested.IsImplicit };
			Inheritor inheritor = new()
			{
				Comment = comment,
				Compilation = requested.Compilation,
				Content = content,
				Inheritdocs = DocumentationInheritance.FindInheritdocs(content) ?? [],
				Key = requested.Key,
				Symbol = requested.Symbol,
			};
			foreach (XElement inheritdoc in inheritor.Inheritdocs)
			{
				if (inheritdoc.Attribute("cref") is XAttribute cref)
				{
					_ = this.CheckCref(inheritor, cref);
				}

				DocumentationInheritance.MoveNodes(from: inheritdoc, before: inheritdoc);
				inheritdoc.Remove();
			}

			comment.AddProblem(
				$"The comment of {_crefs.DescribeOwner(requested.Symbol)} inherits nothing, because putting together everything that it "
					+ "would inherit exceeds the expansion budget. What it inherits from can still be asked about.");

			return comment;
		}

		/// <summary>
		/// Gets what a comment inherits from a type or a member that it names.
		/// </summary>
		/// <param name="inheritor">The comment that inherits, which problems, conflicts, and what it leaves out are added to.</param>
		/// <param name="inheritdoc">The element of the comment that stands for what it inherits.</param>
		/// <param name="cref">The attribute of the element that names the type or the member.</param>
		/// <param name="names">The names to change.</param>
		/// <returns>The parts to inherit, or <see langword="null"/> if there is nothing to inherit.</returns>
		private XElement? InheritFromCref(
			Inheritor inheritor,
			XElement inheritdoc,
			XAttribute cref,
			DocumentationInheritance.NameChanges names)
		{
			if (this.CheckCref(inheritor, cref) is not CrefTarget target)
			{
				return null;
			}

			if (inheritdoc.Annotation<InheritableComment>() is not InheritableComment source)
			{
				this.AddProblem(inheritor, $"the documentation of {target.FullName} depends on it in turn.");

				return null;
			}

			inheritor.Comment.AddProblems(source);
			bool isExplained = source.HasProblems;
			isExplained |= this.AddConflicts(inheritor.Comment, inheritdoc, source, names);
			if (!source.IsDocumented)
			{
				if (inheritor.IsRequested && !isExplained)
				{
					this.AddProblem(inheritor, $"{target.FullName} has no documentation.");
				}

				return null;
			}

			DocumentationInheritance.Replacement replacement = new(
				inheritdoc,
				inheritor.Comment.Omitted ??= new DocumentationInheritance.OmittedParts(),
				inheritor.Size,
				_budget);
			XElement? inherited = replacement.Inherit(
				source.Content ?? new XElement(inheritor.Content.Name),
				target,
				names,
				source.Omitted?.Parts);
			if (inherited is null)
			{
				this.AddFailure(inheritor, inheritdoc, replacement);

				return null;
			}

			inheritor.Size += replacement.Size;
			if (GetMissing(inheritor, inheritdoc, inherited, isExplained) is string missing)
			{
				this.AddProblem(inheritor, $"the documentation of {target.FullName} {missing}.");
			}

			return inherited;
		}

		/// <summary>
		/// Gets what a comment inherits from what its type or member derives from, overrides, or implements.
		/// </summary>
		/// <param name="inheritor">The comment that inherits, which problems, conflicts, and what it leaves out are added to.</param>
		/// <param name="inheritdoc">The element of the comment that stands for what it inherits.</param>
		/// <returns>The parts to inherit, or <see langword="null"/> if there is nothing to inherit.</returns>
		private XElement? InheritFromHierarchy(Inheritor inheritor, XElement inheritdoc)
		{
			if (inheritor.Sources is null)
			{
				this.ChooseSources(inheritor);
			}

			if (inheritor.Sources!.Count > 0)
			{
				return this.InheritFromSources(inheritor, inheritdoc, inheritor.Sources);
			}

			if (inheritor is { IsRequested: true, IsImplicit: false, IsExplained: false })
			{
				this.AddProblem(inheritor, "nothing that it could inherit from has documentation.");
			}

			return null;
		}

		/// <summary>
		/// Gets what a comment inherits from sources of the same rank.
		/// </summary>
		/// <param name="inheritor">The comment that inherits, which problems, conflicts, and what it leaves out are added to.</param>
		/// <param name="inheritdoc">The element of the comment that stands for what it inherits.</param>
		/// <param name="sources">The sources, of which there is at least one.</param>
		/// <returns>The parts to inherit, or <see langword="null"/> if there are none or the sources disagree about them.</returns>
		private XElement? InheritFromSources(
			Inheritor inheritor,
			XElement inheritdoc,
			List<(ISymbol Symbol, InheritableComment Comment)> sources)
		{
			XElement? inherited = null;
			List<XElement>? same = null;
			DocumentationInheritance.NameChanges? typeNames = null;
			DocumentationInheritance.OmittedParts omitted = new();
			DocumentationInheritance.Replacement replacement = new(inheritdoc, omitted, inheritor.Size, _budget);
			long size = 0;
			bool areEqual = true;
			bool isExplained = false;
			foreach ((ISymbol symbol, InheritableComment comment) in sources)
			{
				DocumentationInheritance.NameChanges names = GetNames(symbol);
				isExplained |= comment.HasProblems;
				isExplained |= this.AddConflicts(inheritor.Comment, inheritdoc, comment, names);
				if (!areEqual)
				{
					// Nothing is inherited anymore, so a copy of what the other sources say would be for nothing.
					continue;
				}

				// What the comment has itself is never inherited, so it makes no difference whether the sources agree about that. The
				// same goes for everything that a path doesn't select.
				XElement? parts = replacement.Inherit(
					comment.Content ?? new XElement(inheritor.Content.Name),
					_crefs.GetTarget(symbol),
					names,
					comment.Omitted?.Parts);
				if (parts is null)
				{
					this.AddFailure(inheritor, inheritdoc, replacement);

					return null;
				}

				if (inherited is null)
				{
					inherited = parts;
					size = replacement.Size;
				}
				else if (DocumentationInheritance.AreEqual(inherited, parts, _budget))
				{
					same ??= [];
					same.Add(parts);
				}
				else
				{
					areEqual = false;
				}
			}

			if (areEqual)
			{
				if (same is not null)
				{
					DocumentationInheritance.AddSources(inherited!, same, _budget);
				}

				inheritor.Size += size;
				inheritor.Comment.AddOmitted(omitted);
				if (GetMissing(inheritor, inheritdoc, inherited!, isExplained) is string missing)
				{
					string source = sources.Count == 1
						? this.Describe(sources[0].Symbol)
						: "every interface that it could inherit from";
					this.AddProblem(inheritor, $"the documentation of {source} {missing}.");
				}

				return inherited;
			}

			// The conflicts have everything that the sources say, so nothing of it is left out.
			foreach ((ISymbol symbol, InheritableComment comment) in sources)
			{
				if (comment.GetStatement(_budget) is XElement statement
					&& DocumentationInheritance.Rename(statement, GetNames(symbol), _budget) is XElement renamed)
				{
					inheritor.Comment.AddConflict(_crefs.GetTarget(symbol), renamed, _budget);
				}
			}

			return null;

			DocumentationInheritance.NameChanges GetNames(ISymbol source)
			{
				// What the comment of a type has to change doesn't depend on which type it is, and there can be many of them.
				return source is INamedTypeSymbol
					? typeNames ??= GetRelatedNames(inheritor.Symbol, source, _cancellationToken)
					: GetRelatedNames(inheritor.Symbol, source, _cancellationToken);
			}
		}

		/// <summary>
		/// Determines whether an element of a comment stands for anything that one side of a disagreement says.
		/// </summary>
		/// <param name="inheritdoc">The element, which is still in its comment.</param>
		/// <param name="content">What that side says.</param>
		/// <param name="names">The names that the comment to inherit from has after a change.</param>
		/// <returns><see langword="true"/> if it does; otherwise, <see langword="false"/>.</returns>
		private bool IsConcerned(XElement inheritdoc, XElement content, DocumentationInheritance.NameChanges names)
		{
			if (DocumentationInheritance.GetPath(inheritdoc) is not string path)
			{
				return DocumentationInheritance.IsConcerned(inheritdoc, content, names, _budget);
			}

			// What a path selects doesn't depend on the names, and evaluating it takes much longer than looking it up.
			_concernedPaths ??= [];
			if (!_concernedPaths.TryGetValue((path, content), out bool isConcerned))
			{
				isConcerned = DocumentationInheritance.IsConcerned(inheritdoc, content, names, _budget);
				_concernedPaths.Add((path, content), isConcerned);
			}

			return isConcerned;
		}

		/// <summary>
		/// Sorts the types or members of a rank, so that their order doesn't depend on how the solution was loaded.
		/// </summary>
		/// <param name="rank">The types or members.</param>
		/// <returns>The same ones in their order.</returns>
		private OneOrListOf<ISymbol> Order(OneOrListOf<ISymbol> rank)
		{
			if (rank.Count < 2)
			{
				return rank;
			}

			List<ISymbol> symbols = new(rank.Count);
			foreach (ISymbol symbol in rank)
			{
				symbols.Add(symbol);
			}

			symbols.Sort(this.CompareSources);
			OneOrListOf<ISymbol> ordered = default;
			foreach (ISymbol symbol in symbols)
			{
				ordered = ordered.Add(symbol);
			}

			return ordered;
		}

		/// <summary>
		/// Reads the comment of a type or a member to inherit from.
		/// </summary>
		/// <param name="symbol">The type or the member, with its type arguments.</param>
		/// <param name="compilation">The compilation of the comment that inherits.</param>
		/// <param name="comment">Gets the comment, which doesn't have anything yet if it still has to be expanded.</param>
		/// <returns>
		/// What to expand, or <see langword="null"/> if the comment inherits nothing and is therefore finished, or if the budget is
		/// exhausted.
		/// </returns>
		private Inheritor? ReadSource(ISymbol symbol, CSharpCompilation compilation, out InheritableComment comment)
		{
			comment = new InheritableComment();
			if (_isOrdered
				&& !(_read ??= new HashSet<ISymbol>(SymbolEqualityComparer.IncludeNullability)).Add(symbol)
				&& !_budget.TrySpend(DocumentationLimits.REPEATED_READ_COST))
			{
				return null;
			}

			// What a package or .NET declares isn't in any compilation of the solution, so its crefs are looked up in this one.
			if (_solution.GetProject(symbol.ContainingAssembly, _cancellationToken) is Project project
				&& _compilations.TryGetValue(project.Id, out CSharpCompilation? declaring))
			{
				compilation = declaring;
			}

			ISymbol definition = symbol.OriginalDefinition;
			DocumentationComment documentation = GetDocumentationComment(definition, _cancellationToken);
			if (documentation is { Xml: not null, Content: null })
			{
				comment.AddProblem(
					$"Nothing is inherited from {this.Describe(symbol)}, because the compiler ignores its documentation comment. "
						+ "The XML of the comment isn't well-formed.");
				_finished[symbol] = comment;

				return null;
			}

			SymbolKey key = _keys.Get(symbol);
			List<string>? missingIncludes = _includes.Locate(compilation, documentation);
			Dictionary<string, DocumentationInheritance.TypeArgument>? typeArguments = null;
			XElement? content = documentation.Content;
			long budget = _budget.Remaining;
			bool isImplicit = InheritsImplicitly(definition, documentation);
			if (isImplicit)
			{
				content = DocumentationInheritance.CreateInheriting();
			}
			else if (content is not null && DocumentationInheritance.HasDocumentation(content))
			{
				DocumentationInheritance.IdentifySections(content, key);
				_crefs.Resolve(compilation, definition, content);
				typeArguments = GetTypeArguments(symbol);
				if (typeArguments is not null)
				{
					content = DocumentationInheritance.Copy(
						content,
						new DocumentationInheritance.NameChanges { TypeArguments = typeArguments },
						_budget);
					if (content is null)
					{
						return null;
					}
				}
			}

			if (content is null || DocumentationInheritance.FindInheritdocs(content) is not List<XElement> inheritdocs)
			{
				comment.Complete(content, missingIncludes);
				_finished[symbol] = comment;

				return null;
			}

			return new Inheritor
			{
				Comment = comment,
				Compilation = compilation,
				Content = content,
				Inheritdocs = inheritdocs,
				IsImplicit = isImplicit,
				Key = key,
				MissingIncludes = missingIncludes,
				ReadingCost = budget - _budget.Remaining,
				Symbol = symbol,
				TypeArguments = typeArguments,
			};
		}

		/// <summary>
		/// Removes the latest comments that are cut off at one on the path.
		/// </summary>
		/// <param name="start">The number of comments that stay, which are the earliest ones.</param>
		/// <returns>The types or members whose comments were removed.</returns>
		private List<ISymbol> RemoveCutOff(int start)
		{
			List<ISymbol> removed = _cutOff.GetRange(start, _cutOff.Count - start);
			_cutOff.RemoveRange(start, removed.Count);
			foreach (ISymbol symbol in removed)
			{
				_ = _provisional!.Remove(symbol);
			}

			return removed;
		}

		/// <summary>
		/// Removes each source whose interface is a base of the interface of another source that has documentation.
		/// </summary>
		/// <remarks>
		/// Whatever hides an interface also hides all of its bases, so an interface that is already hidden has nothing to add. Roslyn
		/// lists each interface before its bases, which leaves only those that nothing hides to look at. In another order, this would
		/// take longer, but remove the same sources.
		/// </remarks>
		/// <param name="sources">The interfaces, or members of them, with their comments.</param>
		private void RemoveHidden(List<(ISymbol Symbol, InheritableComment Comment)> sources)
		{
			_hidden.Clear();
			foreach ((ISymbol symbol, InheritableComment comment) in sources)
			{
				INamedTypeSymbol type = symbol as INamedTypeSymbol ?? symbol.ContainingType;
				if (comment.IsDocumented && !_hidden.Contains(type))
				{
					foreach (INamedTypeSymbol hidden in type.AllInterfaces)
					{
						_ = _hidden.Add(hidden);
					}
				}
			}

			_ = sources.RemoveAll(source => _hidden.Contains(source.Symbol as INamedTypeSymbol ?? source.Symbol.ContainingType));
		}

		/// <summary>
		/// Replaces each element of a comment that stands for inherited documentation by that.
		/// </summary>
		/// <param name="inheritor">The comment.</param>
		private void ReplaceInheritdocs(Inheritor inheritor)
		{
			// The comment can have a part itself, ask for it with a path, or get it because it stands for everything. This order makes the
			// first of these win, wherever the elements are. After that, what was inherited first wins over what comes later.
			DocumentationInheritance.NameChanges? crefNames = null;
			inheritor.Size = DocumentationInheritance.Measure(
				inheritor.Content,
				DocumentationInheritance.NameChanges.None,
				DocumentationLimits.MAX_COMMENT_SIZE);
			foreach (XElement inheritdoc in inheritor.Inheritdocs)
			{
				DocumentationInheritance.MoveNodes(from: inheritdoc, before: inheritdoc);
				XElement? inherited;
				if (inheritdoc.Attribute("cref") is XAttribute cref)
				{
					crefNames ??= new DocumentationInheritance.NameChanges
					{
						KnownParameters = GetParameterNames(inheritor.Symbol, _cancellationToken),
						KnownTypeParameters = GetTypeParameterNames(inheritor.Symbol, _cancellationToken),
						TypeArguments = inheritor.TypeArguments,
					};
					inherited = this.InheritFromCref(inheritor, inheritdoc, cref, crefNames);
				}
				else
				{
					inherited = this.InheritFromHierarchy(inheritor, inheritdoc);
				}

				if (inherited is not null && DocumentationInheritance.IsNestedTooDeep(inheritdoc, inherited))
				{
					this.AddProblem(
						inheritor,
						$"more than {DocumentationLimits.MAX_NESTING} elements would be inside each other.");
					inherited = null;
				}

				DocumentationInheritance.Replace(inheritdoc, inherited, _budget);
			}
		}

		/// <summary>
		/// Starts to expand a comment.
		/// </summary>
		/// <param name="inheritor">The comment.</param>
		/// <param name="unfinished">The comments that wait for it, which it is added to.</param>
		private void Start(Inheritor inheritor, Stack<Inheritor> unfinished)
		{
			_cancellationToken.ThrowIfCancellationRequested();
			inheritor.Number = ++_started;
			inheritor.FirstCutOff = _cutOff.Count;
			inheritor.LookFor(this.FindSources(inheritor));
			_path.Add(inheritor.Key, inheritor.Number);
			if (_cycles?.GetValueOrDefault(inheritor.Key) is Cycle cycle)
			{
				inheritor.Cycle = cycle;
				cycle.Expanding++;
			}

			unfinished.Push(inheritor);
		}

		/// <summary>
		/// Starts again with the comment that the question is about, because the first cycle was found.
		/// </summary>
		/// <remarks>
		/// In a cycle, it matters which interface comes first, and Roslyn doesn't always have them in the same order. Ordering them takes
		/// much longer than everything else, so that only happens if there is a cycle. What is finished before the first one doesn't
		/// depend on any order, and is needed in every other one too, so it stays.
		/// </remarks>
		/// <param name="requested">The comment.</param>
		/// <param name="unfinished">The comments that were started, which are only the requested one afterwards.</param>
		private void StartAgain(Inheritor requested, Stack<Inheritor> unfinished)
		{
			foreach (Inheritor inheritor in unfinished)
			{
				_budget.Return(inheritor.ReadingCost);
			}

			_isOrdered = true;
			_path.Clear();
			unfinished.Clear();
			this.Start(requested, unfinished);
		}

		/// <summary>
		/// Gets the comment of a type or a member to inherit from, if it can be used as it is.
		/// </summary>
		/// <param name="inheritor">The comment that inherits.</param>
		/// <param name="symbol">The type or the member, with its type arguments.</param>
		/// <param name="comment">
		/// Gets the comment, or <see langword="null"/> if it depends on the comment that inherits, or has to be read first.
		/// </param>
		/// <returns><see langword="true"/> if nothing has to be read; otherwise, <see langword="false"/>.</returns>
		private bool TryGetSource(Inheritor inheritor, ISymbol symbol, out InheritableComment? comment)
		{
			// A comment of a cycle that is being expanded again would bring what was inherited from there in the other direction.
			if (_finished.TryGetValue(symbol, out comment) && comment.Cycle is not { Expanding: > 0 })
			{
				return true;
			}

			if (_provisional is not null && _provisional.TryGetValue(symbol, out (InheritableComment Comment, int Lowest) provisional))
			{
				comment = provisional.Comment;
				inheritor.Lowest = Math.Min(inheritor.Lowest, provisional.Lowest);

				return true;
			}

			comment = null;
			if (!_path.TryGetValue(_keys.Get(symbol), out int number))
			{
				return false;
			}

			inheritor.Lowest = Math.Min(inheritor.Lowest, number);

			return true;
		}
	}

	/// <summary>
	/// Represents comments that all inherit from each other.
	/// </summary>
	private sealed class Cycle
	{
		/// <summary>
		/// Gets or sets how many of the comments are being expanded at the moment.
		/// </summary>
		/// <value>The number. While it isn't zero, none of those that are finished can be used.</value>
		public int Expanding { get; set; }
	}

	/// <summary>
	/// Represents a comment with what it inherits, and with what came up while finding that out.
	/// </summary>
	private sealed class InheritableComment
	{
		private Dictionary<CrefTarget, OneOrListOf<XElement>>? _conflictsBySource;
		private List<Problem>? _problems;
		private XElement? _statement;

		/// <summary>
		/// Gets the documentation that interfaces disagree about.
		/// </summary>
		/// <value>
		/// Each interface or member of one with its whole comment, or <see langword="null"/> if there is no disagreement. Other
		/// comments can have the same elements, so they never change. They can also have the same list, so only this comment adds to it.
		/// </value>
		public List<(CrefTarget Source, XElement Content)>? Conflicts { get; private set; }

		/// <summary>
		/// Gets or sets the elements of the comment.
		/// </summary>
		/// <value>The element that contains them, or <see langword="null"/> if the comment says nothing.</value>
		public XElement? Content { get; set; }

		/// <summary>
		/// Gets or sets the comments that this one inherits from and that inherit from it.
		/// </summary>
		/// <value>The cycle, or <see langword="null"/> if there is none.</value>
		public Cycle? Cycle { get; set; }

		/// <summary>
		/// Gets a value that indicates whether <see cref="GetProblems"/> has anything to return.
		/// </summary>
		/// <value><see langword="true"/> if it does; otherwise, <see langword="false"/>.</value>
		public bool HasProblems => _problems is not null;

		/// <summary>
		/// Gets a value that indicates whether there is anything to inherit from this comment.
		/// </summary>
		/// <value>
		/// <see langword="true"/> if there is, which includes documentation that interfaces disagree about; otherwise,
		/// <see langword="false"/>.
		/// </value>
		public bool IsDocumented => this.Content is not null || this.Conflicts is not null;

		/// <summary>
		/// Gets a value that indicates whether nobody wrote this comment.
		/// </summary>
		/// <value>
		/// <see langword="true"/> if it only has what the member overrides or implements; otherwise, <see langword="false"/>, also if
		/// that is the case for a comment that it inherits from.
		/// </value>
		public bool IsImplicit { get; init; }

		/// <summary>
		/// Gets or sets what the comment doesn't inherit because something nearer already has the same part.
		/// </summary>
		/// <remarks>
		/// That is either the comment itself or one between it and the source. Only the name of each part is known here, not its text.
		/// </remarks>
		/// <value>The parts, those of nearer sources first, or <see langword="null"/> if nothing was added yet.</value>
		public DocumentationInheritance.OmittedParts? Omitted { get; set; }

		/// <summary>
		/// Adds one side of a disagreement, unless it is already there.
		/// </summary>
		/// <param name="source">The interface or the member of one.</param>
		/// <param name="content">Its comment.</param>
		/// <param name="budget">What pays for comparing it with others. If it is exhausted, the side can be there twice.</param>
		public void AddConflict(CrefTarget source, XElement content, ExpansionBudget budget)
		{
			this.KeepConflicts(additional: 1);
			ref OneOrListOf<XElement> sides = ref CollectionsMarshal.GetValueRefOrAddDefault(_conflictsBySource, source, out _);
			foreach (XElement known in sides)
			{
				if (known == content || DocumentationInheritance.AreEqual(known, content, budget))
				{
					return;
				}
			}

			sides = sides.Add(content);
			this.Conflicts!.Add((source, content));
		}

		/// <summary>
		/// Adds all sides of the disagreement that another comment has, unless they are already there.
		/// </summary>
		/// <param name="sides">The list of the other comment, which this one uses too if it has none yet.</param>
		/// <param name="budget">What pays for comparing them with others.</param>
		public void AddConflicts(List<(CrefTarget Source, XElement Content)> sides, ExpansionBudget budget)
		{
			if (this.Conflicts is null)
			{
				this.Conflicts = sides;

				return;
			}

			// Comments that inherit from the same ones often have the same sides in the same order, and comparing the lists is much
			// cheaper than looking for each side.
			if (CollectionsMarshal.AsSpan(sides).SequenceEqual(CollectionsMarshal.AsSpan(this.Conflicts)))
			{
				return;
			}

			this.KeepConflicts(sides.Count);
			foreach ((CrefTarget source, XElement content) in sides)
			{
				this.AddConflict(source, content, budget);
			}
		}

		/// <summary>
		/// Adds the problem that the comment would be too large with what an element of it stands for.
		/// </summary>
		/// <param name="problem">The problem.</param>
		/// <param name="element">The identity of the type or the member with the number of the element in its comment.</param>
		public void AddExcess(string problem, (SymbolKey Key, int Index) element)
		{
			_problems ??= [];
			_problems.Add(new Problem(problem, Source: null, element));
		}

		/// <summary>
		/// Adds the parts that this comment doesn't inherit, unless they are already there.
		/// </summary>
		/// <param name="omitted">The parts, which nothing else can add to afterwards.</param>
		public void AddOmitted(DocumentationInheritance.OmittedParts omitted)
		{
			if (this.Omitted is null)
			{
				this.Omitted = omitted;

				return;
			}

			foreach (DocumentationInheritance.SourcePart part in omitted.Parts ?? [])
			{
				this.Omitted.Add(part);
			}
		}

		/// <summary>
		/// Adds a problem.
		/// </summary>
		/// <param name="problem">The problem.</param>
		public void AddProblem(string problem)
		{
			_problems ??= [];
			_problems.Add(new Problem(problem, Source: null, Excess: null));
		}

		/// <summary>
		/// Adds the problems of another comment that this one inherits from.
		/// </summary>
		/// <remarks>
		/// This only remembers the other comment. Many comments can pass on the same problems, and only the comment that was asked about
		/// needs them.
		/// </remarks>
		/// <param name="source">The other comment, which has to be finished.</param>
		public void AddProblems(InheritableComment source)
		{
			if (source.HasProblems)
			{
				_problems ??= [];
				_problems.Add(new Problem(Text: null, source, Excess: null));
			}
		}

		/// <summary>
		/// Sets what the comment says after everything that it inherits was added.
		/// </summary>
		/// <param name="content">The elements of the comment, or <see langword="null"/> if it has none.</param>
		/// <param name="missingIncludes">The problems for includes that aren't in the comment anymore, if any.</param>
		public void Complete(XElement? content, List<string>? missingIncludes)
		{
			_conflictsBySource = null;
			this.Content = content is not null && DocumentationInheritance.HasDocumentation(content) ? content : null;
			foreach (string problem in missingIncludes ?? [])
			{
				this.AddProblem(problem);
			}
		}

		/// <summary>
		/// Gets the reasons that the comment doesn't have everything that it should inherit.
		/// </summary>
		/// <remarks>
		/// Each comment is only looked at once, however many others inherit from it. If comments would be too large, the first one of
		/// them has the number of the others, because every comment that inherits from it can be too large for the same reason.
		/// </remarks>
		/// <returns>
		/// The problems in the order that they came up in, without repetitions, or <see langword="null"/> if there are none.
		/// </returns>
		public List<string>? GetProblems()
		{
			if (_problems is null)
			{
				return null;
			}

			List<string> problems = [];
			HashSet<string> known = new(StringComparer.Ordinal);
			HashSet<(SymbolKey Key, int Index)>? excesses = null;
			int firstExcess = 0;
			HashSet<InheritableComment> visited = [];
			Stack<(InheritableComment Comment, int Next)> path = [];
			path.Push((this, 0));
			while (path.TryPop(out (InheritableComment Comment, int Next) current))
			{
				if (current.Next == current.Comment._problems!.Count)
				{
					continue;
				}

				path.Push((current.Comment, current.Next + 1));
				(string? text, InheritableComment? source, (SymbolKey Key, int Index)? excess) = current.Comment._problems[current.Next];
				if (source is not null)
				{
					if (visited.Add(source))
					{
						path.Push((source, 0));
					}
				}
				else if (excess is null)
				{
					if (known.Add(text!))
					{
						problems.Add(text!);
					}
				}
				else
				{
					if (excesses is null)
					{
						firstExcess = problems.Count;
						problems.Add(text!);
					}

					excesses ??= [];
					_ = excesses.Add(excess.Value);
				}
			}

			if (excesses?.Count > 1)
			{
				problems[firstExcess] += excesses.Count == 2
					? " The same is true for one other inheritdoc that this documentation depends on."
					: $" The same is true for {excesses.Count - 1} other inheritdocs that this documentation depends on.";
			}

			return problems;
		}

		/// <summary>
		/// Gets what the comment says for a list of conflicts.
		/// </summary>
		/// <remarks>
		/// All lists get the same element, because every comment below a disagreement has such a list.
		/// </remarks>
		/// <param name="budget">What pays for the copy when it is needed for the first time.</param>
		/// <returns>
		/// A copy of <see cref="Content"/> that never changes, or <see langword="null"/> if the comment says nothing or the budget is
		/// exhausted.
		/// </returns>
		public XElement? GetStatement(ExpansionBudget budget)
		{
			return this.Content is null ? null
				: _statement ??= DocumentationInheritance.Copy(this.Content, DocumentationInheritance.NameChanges.None, budget);
		}

		/// <summary>
		/// Gives this comment a list of conflicts of its own, if it doesn't have one yet.
		/// </summary>
		/// <param name="additional">The number of sides that can be added at once.</param>
		[MemberNotNull(nameof(_conflictsBySource))]
		private void KeepConflicts(int additional)
		{
			if (_conflictsBySource is not null)
			{
				if (additional > 1)
				{
					_ = _conflictsBySource.EnsureCapacity(_conflictsBySource.Count + additional);
					_ = this.Conflicts!.EnsureCapacity(this.Conflicts.Count + additional);
				}

				return;
			}

			List<(CrefTarget Source, XElement Content)> shared = this.Conflicts ?? [];
			_conflictsBySource = new Dictionary<CrefTarget, OneOrListOf<XElement>>(shared.Count + additional);
			this.Conflicts = new List<(CrefTarget Source, XElement Content)>(shared.Count + additional);
			this.Conflicts.AddRange(shared);
			foreach ((CrefTarget source, XElement content) in shared)
			{
				ref OneOrListOf<XElement> sides = ref CollectionsMarshal.GetValueRefOrAddDefault(_conflictsBySource, source, out _);
				sides = sides.Add(content);
			}
		}

		/// <summary>
		/// Represents a reason that a comment doesn't have everything that it should inherit, or another comment with such reasons.
		/// </summary>
		/// <param name="Text">The problem, or <see langword="null"/> if it is that of another comment.</param>
		/// <param name="Source">The other comment, or <see langword="null"/> if the problem is that of this one.</param>
		/// <param name="Excess">
		/// The element that would make a comment too large, as the identity of the type or the member with the number of the element in
		/// its comment, or <see langword="null"/> if the problem is another one.
		/// </param>
		private readonly record struct Problem(string? Text, InheritableComment? Source, (SymbolKey Key, int Index)? Excess);
	}

	/// <summary>
	/// Represents a comment that inherits, until it has everything that it inherits.
	/// </summary>
	private sealed class Inheritor
	{
		/// <summary>
		/// Gets what to add problems, conflicts, and omitted parts to.
		/// </summary>
		/// <value>The comment, which doesn't have any content yet unless the query is about it.</value>
		public required InheritableComment Comment { get; init; }

		/// <summary>
		/// Gets the compilation that declares the type or the member, or one that refers to it if no project does.
		/// </summary>
		/// <value>The compilation.</value>
		public required CSharpCompilation Compilation { get; init; }

		/// <summary>
		/// Gets the elements of the comment.
		/// </summary>
		/// <value>The element that contains them.</value>
		public required XElement Content { get; init; }

		/// <summary>
		/// Gets or sets the cycle that the comment is known to be in, because another comment of it was expanded before.
		/// </summary>
		/// <value>The cycle, or <see langword="null"/> if none is known.</value>
		public Cycle? Cycle { get; set; }

		/// <summary>
		/// Gets or sets the number of comments that were already cut off at one on the path when this one was started.
		/// </summary>
		/// <value>The number. Those that were added later are cut off at this comment or at one in front of it.</value>
		public int FirstCutOff { get; set; }

		/// <summary>
		/// Gets or sets the comment of the last type or member that <see cref="Needed"/> returned.
		/// </summary>
		/// <value>The comment, or <see langword="null"/> if it depends on this one in turn.</value>
		public InheritableComment? Found { get; set; }

		/// <summary>
		/// Gets the elements of the comment that stand for what it inherits.
		/// </summary>
		/// <value>
		/// The elements in the order to replace them in. Each one with a cref gets the <see cref="InheritableComment"/> to inherit from as
		/// an annotation.
		/// </value>
		public required List<XElement> Inheritdocs { get; init; }

		/// <summary>
		/// Gets or sets a value that indicates whether a problem says why one of the sources has no documentation.
		/// </summary>
		/// <value><see langword="true"/> if it does; otherwise, <see langword="false"/>.</value>
		public bool IsExplained { get; set; }

		/// <summary>
		/// Gets a value that indicates whether nobody wrote that the type or the member inherits documentation.
		/// </summary>
		/// <value><see langword="true"/> if nobody did; otherwise, <see langword="false"/>.</value>
		public bool IsImplicit { get; init; }

		/// <summary>
		/// Gets a value that indicates whether the query is about this comment, and not only about one that inherits from it.
		/// </summary>
		/// <value><see langword="true"/> if it is; otherwise, <see langword="false"/>.</value>
		public bool IsRequested { get; init; }

		/// <summary>
		/// Gets what identifies the type or the member.
		/// </summary>
		/// <value>The identity of its definition.</value>
		public required SymbolKey Key { get; init; }

		/// <summary>
		/// Gets or sets the lowest <see cref="Number"/> of the comments that anything was cut off at.
		/// </summary>
		/// <value>The number, which is that of this comment if it doesn't depend on any in front of it.</value>
		public int Lowest { get; set; }

		/// <summary>
		/// Gets the problems for includes that aren't in the comment anymore.
		/// </summary>
		/// <value>The problems, or <see langword="null"/> if there are none.</value>
		public List<string>? MissingIncludes { get; init; }

		/// <summary>
		/// Gets the types and members whose comments this one still needs.
		/// </summary>
		/// <value>An enumerator that is in front of the next one, or <see langword="null"/> before the comment is started.</value>
		public IEnumerator<ISymbol>? Needed { get; private set; }

		/// <summary>
		/// Gets or sets how many comments were started before this one, and this one.
		/// </summary>
		/// <value>The number, which no other comment has.</value>
		public int Number { get; set; }

		/// <summary>
		/// Gets or sets the types and members that the comment can inherit from if it doesn't name one.
		/// </summary>
		/// <value>
		/// Those of each rank, up to the first one that has documentation, with their comments. A comment is <see langword="null"/> if it
		/// depends on this one in turn. Those without documentation or a problem aren't included, because they add nothing.
		/// </value>
		public OneOrListOf<List<(ISymbol Symbol, InheritableComment? Comment)>> Ranks { get; set; }

		/// <summary>
		/// Gets what was spent to read the comment.
		/// </summary>
		/// <value>The cost, which is zero unless the type or the one around the member has type arguments.</value>
		public long ReadingCost { get; init; }

		/// <summary>
		/// Gets or sets the size of the comment so far, with what it inherits.
		/// </summary>
		/// <value>
		/// The size in the way that <see cref="DocumentationInheritance.Measure"/> counts it. It includes elements that were removed
		/// because the comment would have them twice.
		/// </value>
		public long Size { get; set; }

		/// <summary>
		/// Gets or sets the sources among <see cref="Ranks"/> that the comment inherits from.
		/// </summary>
		/// <value>The sources, of which there can be none, or <see langword="null"/> if they weren't chosen yet.</value>
		public List<(ISymbol Symbol, InheritableComment Comment)>? Sources { get; set; }

		/// <summary>
		/// Gets the type or the member that the comment belongs to.
		/// </summary>
		/// <value>The symbol, with its type arguments.</value>
		public required ISymbol Symbol { get; init; }

		/// <summary>
		/// Gets what the type parameters of the type stand for.
		/// </summary>
		/// <value>The type arguments by name, or <see langword="null"/> if the type has none.</value>
		public Dictionary<string, DocumentationInheritance.TypeArgument>? TypeArguments { get; init; }

		/// <summary>
		/// Starts to look for the sources, and forgets what was found so far.
		/// </summary>
		/// <param name="needed">The types and members whose comments this one needs.</param>
		public void LookFor(IEnumerator<ISymbol> needed)
		{
			this.Lowest = this.Number;
			this.Needed = needed;
			this.Ranks = default;
		}
	}
}
