using System.Collections.Immutable;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SymNet.Analysis;

public static partial class SolutionQueries
{
	/// <summary>
	/// The number of comments that a comment can inherit from in a row, each from the next one.
	/// </summary>
	/// <remarks>
	/// A stack of 1.5 MB has space for at least 600. How many more depends on how the runtime compiled this code (.NET 11.0.1), so only
	/// a limit below that makes the answer the same every time.
	/// </remarks>
	private const int MAX_INHERITANCE_DEPTH = 400;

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
	/// The path has each type and member that is being expanded, and only those close a cycle. Everything that is finished is kept and
	/// used again, so referring to the same source twice is neither a problem nor slow.
	/// </para>
	/// </remarks>
	private sealed class InheritanceResolver
	{
		/// <summary>
		/// What stands for every comment that is beyond the limit. It makes whatever inherits from it exceed the limit too.
		/// </summary>
		private static readonly InheritableComment s_tooDeep = new() { Depth = MAX_INHERITANCE_DEPTH };

		private readonly CancellationToken _cancellationToken;
		private readonly Dictionary<ProjectId, CSharpCompilation> _compilations;
		private readonly CrefResolver _crefs;
		private readonly Dictionary<ISymbol, InheritableComment> _finished = new(SymbolEqualityComparer.Default);
		private readonly HashSet<ISymbol> _hidden = new(SymbolEqualityComparer.Default);
		private readonly SymbolKeys _keys;
		private readonly HashSet<SymbolKey> _path = [];
		private readonly Solution _solution;

		// Whether each path selects anything of a comment that is a side of a disagreement. Every comment below it asks that again.
		private Dictionary<(string Path, XElement Content), bool>? _concernedPaths;

		/// <summary>
		/// Initializes a new <see cref="InheritanceResolver"/> instance for an answer.
		/// </summary>
		/// <param name="solution">The solution.</param>
		/// <param name="compilations">The compilations of every project that can declare something to inherit from.</param>
		/// <param name="keys">The identities of the symbols that the query knows.</param>
		/// <param name="crefs">What finds out what the crefs in inherited comments refer to.</param>
		/// <param name="cancellationToken">The token that cancels the query.</param>
		public InheritanceResolver(
			Solution solution,
			Dictionary<ProjectId, CSharpCompilation> compilations,
			SymbolKeys keys,
			CrefResolver crefs,
			CancellationToken cancellationToken)
		{
			_cancellationToken = cancellationToken;
			_compilations = compilations;
			_crefs = crefs;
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
		/// <returns>The comment, with the problems and conflicts that came up, and what it doesn't inherit.</returns>
		public InheritableComment Expand(ISymbol symbol, CSharpCompilation compilation, XElement content, bool isImplicit)
		{
			InheritableComment comment = new() { Content = content, IsImplicit = isImplicit };
			SymbolKey key = _keys.Get(symbol);
			_ = _path.Add(key);
			this.ReplaceInheritdocs(
				new Inheritor(symbol, compilation, comment, content, TypeArguments: null, isImplicit, IsRequested: true));
			_ = _path.Remove(key);
			if (comment.Depth > MAX_INHERITANCE_DEPTH)
			{
				// Where the limit was reached depends on the order of the interfaces, and it can be in many places, so the problem is only
				// about this comment.
				comment.AddProblem($"Some of what {this.DescribeOwner(symbol)} inherits can be missing, because more than "
					+ $"{MAX_INHERITANCE_DEPTH} comments inherit from each other.");
			}

			return comment;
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
			foreach ((_, XElement concerned) in source.Conflicts ?? [])
			{
				if (!this.IsConcerned(inheritdoc, concerned, names))
				{
					continue;
				}

				// If only one side has what the element stands for, that is what they disagree about, so this needs all of them.
				foreach ((CrefTarget candidate, XElement content) in source.Conflicts!)
				{
					comment.AddConflict(candidate, DocumentationInheritance.Rename(content, names));
				}

				return true;
			}

			return false;
		}

		/// <summary>
		/// Adds the problem that the path of an element can't select anything.
		/// </summary>
		/// <param name="inheritor">The comment that has the element.</param>
		/// <param name="inheritdoc">The element.</param>
		private void AddInvalidPath(Inheritor inheritor, XElement inheritdoc)
		{
			string path = inheritdoc.Attribute("path")!.Value;
			this.AddProblem(inheritor, $"its path '{path}' isn't an XPath expression that selects elements or text.");
		}

		/// <summary>
		/// Adds a problem that explains why an element of a comment adds nothing.
		/// </summary>
		/// <param name="inheritor">The comment that has the element.</param>
		/// <param name="reason">The rest of the sentence after the word because.</param>
		private void AddProblem(Inheritor inheritor, string reason)
		{
			inheritor.Comment.AddProblem(
				$"The inheritdoc in the comment of {this.DescribeOwner(inheritor.Symbol)} adds nothing, because {reason}");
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
			return result != 0 ? result : string.CompareOrdinal(x.ToDisplayString(), y.ToDisplayString());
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
		/// Gets the name of what a comment belongs to for a message.
		/// </summary>
		/// <param name="symbol">The type, the member, or the extension block.</param>
		/// <returns>The name, or words that say which extension block it is.</returns>
		private string DescribeOwner(ISymbol symbol)
		{
			return symbol is INamedTypeSymbol { TypeKind: TypeKind.Extension }
				? "the extension block around the member"
				: this.Describe(symbol);
		}

		/// <summary>
		/// Gets the comment of a type or a member to inherit from, with what it inherits itself.
		/// </summary>
		/// <param name="symbol">The type or the member, with its type arguments.</param>
		/// <param name="compilation">The compilation of the comment that inherits.</param>
		/// <returns>The comment, or <see langword="null"/> if it depends on the comment that inherits.</returns>
		private InheritableComment? GetSource(ISymbol symbol, CSharpCompilation compilation)
		{
			if (_finished.TryGetValue(symbol, out InheritableComment? comment))
			{
				return comment;
			}

			_cancellationToken.ThrowIfCancellationRequested();
			if (_path.Count > MAX_INHERITANCE_DEPTH || !RuntimeHelpers.TryEnsureSufficientExecutionStack())
			{
				// This isn't finished, because there can be a shorter way to the same comment.
				return s_tooDeep;
			}

			SymbolKey key = _keys.Get(symbol);
			if (!_path.Add(key))
			{
				return null;
			}

			comment = this.ReadSource(symbol, compilation);
			_ = _path.Remove(key);
			_finished.Add(symbol, comment);

			return comment;
		}

		/// <summary>
		/// Gets the comments of one rank that a comment can inherit from.
		/// </summary>
		/// <param name="inheritor">The comment that inherits, which the problems of the others are added to.</param>
		/// <param name="rank">The types or members of the rank.</param>
		/// <param name="isExplained">
		/// Set to <see langword="true"/> if a problem says why one of them has no documentation; otherwise, it stays the same.
		/// </param>
		/// <returns>
		/// Those that have documentation, in an order that is always the same. An interface that another one of them inherits from
		/// isn't included.
		/// </returns>
		private List<(ISymbol Symbol, InheritableComment Comment)> GetSources(
			Inheritor inheritor,
			OneOrListOf<ISymbol> rank,
			ref bool isExplained)
		{
			List<(ISymbol Symbol, InheritableComment Comment)> sources = new(rank.Count);
			foreach (ISymbol symbol in rank)
			{
				if (this.GetSource(symbol, inheritor.Compilation) is InheritableComment comment)
				{
					sources.Add((symbol, comment));
				}
				else if (!inheritor.IsImplicit)
				{
					this.AddProblem(inheritor, $"the documentation of {this.Describe(symbol)} depends on it in turn.");
					isExplained = true;
				}
			}

			if (sources.Count > 1)
			{
				this.RemoveHidden(sources);
			}

			foreach ((_, InheritableComment comment) in sources)
			{
				inheritor.Comment.AddDepth(comment);
				isExplained |= comment.IsIncomplete;
			}

			// Only what adds something needs an order. In a large hierarchy without documentation, nothing does.
			_ = sources.RemoveAll(static source => !source.Comment.IsDocumented && !source.Comment.HasProblems);
			if (sources.Count > 1)
			{
				sources.Sort((x, y) => this.CompareSources(x.Symbol, y.Symbol));
			}

			foreach ((_, InheritableComment comment) in sources)
			{
				inheritor.Comment.AddProblems(comment);
			}

			_ = sources.RemoveAll(static source => !source.Comment.IsDocumented);

			return sources;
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

			if (this.GetSource(target.Symbol, inheritor.Compilation) is not InheritableComment source)
			{
				this.AddProblem(inheritor, $"the documentation of {target.FullName} depends on it in turn.");

				return null;
			}

			inheritor.Comment.AddDepth(source);
			inheritor.Comment.AddProblems(source);
			bool isExplained = source.IsIncomplete;
			isExplained |= this.AddConflicts(inheritor.Comment, inheritdoc, source, names);
			if (!source.IsDocumented)
			{
				if (inheritor.IsRequested && !isExplained)
				{
					this.AddProblem(inheritor, $"{target.FullName} has no documentation.");
				}

				return null;
			}

			XElement? inherited = DocumentationInheritance.Inherit(
				inheritdoc,
				source.Content ?? new XElement(inheritor.Content.Name),
				target,
				names,
				inheritor.Comment.Omitted ??= new DocumentationInheritance.OmittedParts(),
				source.Omitted?.Parts);
			if (inherited is null)
			{
				this.AddInvalidPath(inheritor, inheritdoc);

				return null;
			}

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
			bool isExplained = false;
			foreach (OneOrListOf<ISymbol> rank in GetRanks(inheritor.Symbol, _cancellationToken))
			{
				List<(ISymbol Symbol, InheritableComment Comment)> sources = this.GetSources(inheritor, rank, ref isExplained);
				if (sources.Count > 0)
				{
					return this.InheritFromSources(inheritor, inheritdoc, sources);
				}
			}

			if (inheritor is { IsRequested: true, IsImplicit: false } && !isExplained)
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
			bool areEqual = true;
			bool isExplained = false;
			foreach ((ISymbol symbol, InheritableComment comment) in sources)
			{
				DocumentationInheritance.NameChanges names = GetNames(symbol);
				isExplained |= comment.IsIncomplete;
				isExplained |= this.AddConflicts(inheritor.Comment, inheritdoc, comment, names);

				// What the comment has itself is never inherited, so it makes no difference whether the sources agree about that. The
				// same goes for everything that a path doesn't select.
				XElement? parts = DocumentationInheritance.Inherit(
					inheritdoc,
					comment.Content ?? new XElement(inheritor.Content.Name),
					_crefs.GetTarget(symbol),
					names,
					omitted,
					comment.Omitted?.Parts);
				if (parts is null)
				{
					this.AddInvalidPath(inheritor, inheritdoc);

					return null;
				}

				if (inherited is null)
				{
					inherited = parts;
				}
				else if (areEqual && DocumentationInheritance.AreEqual(inherited, parts))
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
					DocumentationInheritance.AddSources(inherited!, same);
				}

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
				if (comment.GetStatement() is XElement statement)
				{
					inheritor.Comment.AddConflict(
						_crefs.GetTarget(symbol),
						DocumentationInheritance.Rename(statement, GetNames(symbol)));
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
				return DocumentationInheritance.IsConcerned(inheritdoc, content, names);
			}

			// What a path selects doesn't depend on the names, and evaluating it takes much longer than looking it up.
			_concernedPaths ??= [];
			if (!_concernedPaths.TryGetValue((path, content), out bool isConcerned))
			{
				isConcerned = DocumentationInheritance.IsConcerned(inheritdoc, content, names);
				_concernedPaths.Add((path, content), isConcerned);
			}

			return isConcerned;
		}

		/// <summary>
		/// Reads the comment of a type or a member to inherit from, and adds what it inherits itself.
		/// </summary>
		/// <param name="symbol">The type or the member, with its type arguments.</param>
		/// <param name="compilation">The compilation of the comment that inherits.</param>
		/// <returns>The comment.</returns>
		private InheritableComment ReadSource(ISymbol symbol, CSharpCompilation compilation)
		{
			// What a package or .NET declares isn't in any compilation of the solution, so its crefs are looked up in this one.
			if (_solution.GetProject(symbol.ContainingAssembly, _cancellationToken) is Project project
				&& _compilations.TryGetValue(project.Id, out CSharpCompilation? declaring))
			{
				compilation = declaring;
			}

			InheritableComment comment = new();
			ISymbol definition = symbol.OriginalDefinition;
			DocumentationComment documentation = GetDocumentationComment(definition, _cancellationToken);
			if (documentation is { Xml: not null, Content: null })
			{
				comment.AddProblem(
					$"Nothing is inherited from {this.Describe(symbol)}, because the compiler ignores its documentation comment. "
						+ "The XML of the comment isn't well-formed.");

				return comment;
			}

			Dictionary<string, DocumentationInheritance.TypeArgument>? typeArguments = GetTypeArguments(symbol);
			XElement? content = documentation.Content;
			bool isImplicit = InheritsImplicitly(definition, documentation);
			if (isImplicit)
			{
				content = DocumentationInheritance.CreateInheriting();
			}
			else if (content is null || !DocumentationInheritance.HasDocumentation(content))
			{
				return comment;
			}
			else
			{
				_crefs.Resolve(compilation, definition, content);
				if (typeArguments is not null)
				{
					content = DocumentationInheritance.Copy(
						content,
						new DocumentationInheritance.NameChanges { TypeArguments = typeArguments });
				}
			}

			this.ReplaceInheritdocs(new Inheritor(symbol, compilation, comment, content, typeArguments, isImplicit, IsRequested: false));
			if (documentation.Xml is not null && IsIncludeMissing(definition, documentation.Xml, _cancellationToken))
			{
				comment.AddProblem(MISSING_INCLUDE);
			}

			if (DocumentationInheritance.HasDocumentation(content))
			{
				comment.Content = content;
			}

			return comment;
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
			foreach (XElement inheritdoc in DocumentationInheritance.FindInheritdocs(inheritor.Content) ?? [])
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

				DocumentationInheritance.Replace(inheritdoc, inherited);
			}
		}
	}

	/// <summary>
	/// Represents a comment with what it inherits, and with what came up while finding that out.
	/// </summary>
	private sealed class InheritableComment
	{
		private Dictionary<CrefTarget, OneOrListOf<XElement>>? _conflictsBySource;
		private List<(string? Problem, InheritableComment? Source)>? _problems;
		private XElement? _statement;

		/// <summary>
		/// Gets the documentation that interfaces disagree about.
		/// </summary>
		/// <value>
		/// Each interface or member of one with its whole comment, or <see langword="null"/> if there is no disagreement. Other
		/// comments can have the same elements, so they never change.
		/// </value>
		public List<(CrefTarget Source, XElement Content)>? Conflicts { get; private set; }

		/// <summary>
		/// Gets or sets the elements of the comment.
		/// </summary>
		/// <value>The element that contains them, or <see langword="null"/> if the comment says nothing.</value>
		public XElement? Content { get; set; }

		/// <summary>
		/// Gets or sets the number of comments that this one inherits from in a row, each from the next one.
		/// </summary>
		/// <remarks>
		/// This is the longest way down, also if a part of it was already finished. So it doesn't depend on which way came first.
		/// </remarks>
		/// <value>The number, which is zero if the comment inherits nothing. It is above the limit if anything was left out.</value>
		public int Depth { get; set; }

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
		/// Gets a value that indicates whether anything explains why this comment or one that inherits from it is missing something.
		/// </summary>
		/// <value>
		/// <see langword="true"/> if there is a problem, or if inheriting from this comment exceeds the limit; otherwise,
		/// <see langword="false"/>.
		/// </value>
		public bool IsIncomplete => this.HasProblems || this.Depth >= MAX_INHERITANCE_DEPTH;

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
		public void AddConflict(CrefTarget source, XElement content)
		{
			_conflictsBySource ??= [];
			ref OneOrListOf<XElement> sides = ref CollectionsMarshal.GetValueRefOrAddDefault(_conflictsBySource, source, out _);
			foreach (XElement known in sides)
			{
				if (known == content || DocumentationInheritance.AreEqual(known, content))
				{
					return;
				}
			}

			sides = sides.Add(content);
			this.Conflicts ??= [];
			this.Conflicts.Add((source, content));
		}

		/// <summary>
		/// Adds the comments below another one that this one inherits from to <see cref="Depth"/>.
		/// </summary>
		/// <param name="source">The other comment, which has to be finished.</param>
		public void AddDepth(InheritableComment source)
		{
			this.Depth = Math.Max(this.Depth, source.Depth + 1);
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
			_problems.Add((problem, null));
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
				_problems.Add((null, source));
			}
		}

		/// <summary>
		/// Gets the reasons that the comment doesn't have everything that it should inherit.
		/// </summary>
		/// <remarks>
		/// Each comment is only looked at once, however many others inherit from it.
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
				(string? problem, InheritableComment? source) = current.Comment._problems[current.Next];
				if (problem is null)
				{
					if (visited.Add(source!))
					{
						path.Push((source!, 0));
					}
				}
				else if (known.Add(problem))
				{
					problems.Add(problem);
				}
			}

			return problems;
		}

		/// <summary>
		/// Gets what the comment says for a list of conflicts.
		/// </summary>
		/// <remarks>
		/// All lists get the same element, because every comment below a disagreement has such a list.
		/// </remarks>
		/// <returns>A copy of <see cref="Content"/> that never changes, or <see langword="null"/> if the comment says nothing.</returns>
		public XElement? GetStatement()
		{
			return this.Content is null ? null
				: _statement ??= DocumentationInheritance.Copy(this.Content, DocumentationInheritance.NameChanges.None);
		}
	}

	/// <summary>
	/// Represents a comment that inherits, while what it inherits is being added to it.
	/// </summary>
	/// <param name="Symbol">The type or the member that the comment belongs to, with its type arguments.</param>
	/// <param name="Compilation">The compilation that declares it, or one that refers to it if no project does.</param>
	/// <param name="Comment">What to add problems, conflicts, and omitted parts to.</param>
	/// <param name="Content">The elements of the comment.</param>
	/// <param name="TypeArguments">
	/// What the type parameters of the type stand for, or <see langword="null"/> if it has no type arguments.
	/// </param>
	/// <param name="IsImplicit">Whether nobody wrote that the type or the member inherits documentation.</param>
	/// <param name="IsRequested">Whether the query is about this comment, and not only about one that inherits from it.</param>
	private readonly record struct Inheritor(
		ISymbol Symbol,
		CSharpCompilation Compilation,
		InheritableComment Comment,
		XElement Content,
		Dictionary<string, DocumentationInheritance.TypeArgument>? TypeArguments,
		bool IsImplicit,
		bool IsRequested);
}
