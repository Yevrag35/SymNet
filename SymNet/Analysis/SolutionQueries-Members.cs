using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SymNet.Analysis;

public static partial class SolutionQueries
{
	private static readonly Comparer<FoundMember> s_lastMemberFirst = Comparer<FoundMember>.Create(
		static (x, y) => y.CompareTo(x));

	/// <summary>
	/// Finds the members whose name contains the specified text, whatever type declares them.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The members are the ones that source declares, including those from source generators and those in extension blocks.
	/// Members that the compiler adds aren't included, and neither are accessors. Nested types aren't either, because a search
	/// for types finds them.
	/// </para>
	/// <para>
	/// Some members don't have a simple name of their own. A constructor and a finalizer have the name of their type. An
	/// explicit interface implementation has the name of the member that it implements, without the interface. An indexer
	/// is found as <c>this</c> and by its name in metadata, which usually is <c>Item</c>. An operator is found by its
	/// symbol, by its declaration, such as <c>operator +</c>, and by its name in metadata, such as <c>op_Addition</c>.
	/// </para>
	/// <para>
	/// Exact matches come first. After that, the order is the ordinal one of the members' names, the names of their types,
	/// their documentation IDs, and their projects with the target framework. It is the same each time that the solution is
	/// loaded, and a lower limit returns the start of the same list.
	/// </para>
	/// </remarks>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="name">The text to look for in each member's name, ignoring case.</param>
	/// <param name="kind">The only kind of member to find, or <see langword="null"/> to find every kind.</param>
	/// <param name="maxResults">The highest number of members to return.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>The matching members, with one entry for each project and target framework that declares one.</returns>
	/// <exception cref="AnalysisException">
	/// Thrown when <paramref name="name"/> is blank, <paramref name="kind"/> isn't one of the defined kinds, or
	/// <paramref name="maxResults"/> is less than one.
	/// </exception>
	public static async Task<MemberSearchResult> FindMembersAsync(
		LoadedSolution loaded,
		string name,
		MemberKind? kind,
		int maxResults,
		CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			throw new AnalysisException("The name to search for can't be blank.");
		}

		if (kind is MemberKind requested && !Enum.IsDefined(requested))
		{
			throw new AnalysisException(
				$"'{requested}' isn't a kind of member. The kinds are: {string.Join(", ", Enum.GetNames<MemberKind>())}.");
		}

		if (maxResults < 1)
		{
			throw new AnalysisException("The maximum number of results must be at least one.");
		}

		// The queue never has more members than there are to return. The one to drop for a better one is always in front.
		PriorityQueue<FoundMember, FoundMember> first = new(s_lastMemberFirst);
		int total = 0;
		int totalExact = 0;
		foreach (Project project in loaded.Solution.Projects)
		{
			Compilation? compilation = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
			if (compilation is null)
			{
				continue;
			}

			// Roslyn can also search for members, but that leaves out constructors and operators, matches the interface in the
			// name of an explicit implementation, and takes longer than going through the members of every type.
			ProjectKey? key = null;
			foreach (ISymbol symbol in compilation.GetSymbolsWithName(static _ => true, SymbolFilter.Type, cancellationToken))
			{
				// The members of an extension block come with those of the type around it.
				if (symbol is not INamedTypeSymbol type || type.TypeKind == TypeKind.Extension)
				{
					continue;
				}

				DeclaringType? declaringType = null;
				foreach (ISymbol member in GetWrittenMembers(type))
				{
					// Nested types are in the outer loop too, and a search for types finds them.
					if (member is INamedTypeSymbol || (kind is not null && GetMemberKind(member) != kind))
					{
						continue;
					}

					ReadOnlyMemory<char> memberName = GetSimpleName(member);
					if (!IsMatch(member, memberName.Span, name, out bool isExact))
					{
						continue;
					}

					total++;
					totalExact += isExact ? 1 : 0;

					// This rules out most matches of a common text before anything is created for them.
					if (first.Count == maxResults && first.Peek().CompareName(isExact, memberName.Span) < 0)
					{
						continue;
					}

					key ??= new ProjectKey(loaded.GetIdentity(project));
					declaringType ??= new DeclaringType(key, type.ToDisplayString(s_typeFormat), GetFileLocalSource(loaded, type));
					FoundMember found = new(declaringType, member, memberName, isExact);
					if (first.Count < maxResults)
					{
						first.Enqueue(found, found);
					}
					else
					{
						_ = first.EnqueueDequeue(found, found);
					}
				}
			}
		}

		MemberMatch[] members = new MemberMatch[first.Count];
		for (int i = members.Length - 1; i >= 0; i--)
		{
			members[i] = Describe(loaded, first.Dequeue());
		}

		return new MemberSearchResult(total, totalExact, members, loaded.Problems.Count, loaded.Freshness);
	}

	/// <summary>
	/// Creates the description of a member that a search returns.
	/// </summary>
	/// <param name="loaded">The solution that contains the member.</param>
	/// <param name="found">The member.</param>
	/// <returns>The description.</returns>
	private static MemberMatch Describe(LoadedSolution loaded, FoundMember found)
	{
		ISymbol member = found.Member;

		return new MemberMatch(
			new SymbolIdentity(found.Type.Project.Identity, found.DocumentationId, found.Type.SourceFile),
			found.Type.Name,
			GetKindName(member),
			member.ToDisplayString(s_memberFormat),
			member.ContainingType is { TypeKind: TypeKind.Extension } block ? block.ToDisplayString(s_memberFormat) : null,
			GetLocations(loaded, member));
	}

	/// <summary>
	/// Gets the kind of a member that a search can be limited to.
	/// </summary>
	/// <param name="member">The member.</param>
	/// <returns>The kind.</returns>
	private static MemberKind GetMemberKind(ISymbol member)
	{
		return member switch
		{
			IEventSymbol => MemberKind.Event,
			IFieldSymbol => MemberKind.Field,
			IPropertySymbol => MemberKind.Property,
			IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor } => MemberKind.Constructor,
			IMethodSymbol method when IsOperator(method) => MemberKind.Operator,
			_ => MemberKind.Method,
		};
	}

	/// <summary>
	/// Gets the name of a member without anything that says where it is declared.
	/// </summary>
	/// <param name="member">The member.</param>
	/// <returns>
	/// The name in metadata, without the interface that an explicit implementation has in it. For a constructor or a
	/// finalizer, it is the name of the type instead, as in source.
	/// </returns>
	private static ReadOnlyMemory<char> GetSimpleName(ISymbol member)
	{
		if (member is IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor or MethodKind.Destructor })
		{
			return member.ContainingType.Name.AsMemory();
		}

		string name = member.MetadataName;

		return name.AsMemory(name.LastIndexOf('.') + 1);
	}

	/// <summary>
	/// Gets how source writes the name of an indexer or an operator, which differs from its name in metadata.
	/// </summary>
	/// <param name="member">The member.</param>
	/// <param name="name">The member's simple name in metadata.</param>
	/// <returns>
	/// The name in source, and the part of it that is enough to mean the whole name. Both are <see langword="null"/> for any
	/// other member.
	/// </returns>
	private static (string? Name, string? ShortName) GetWrittenName(ISymbol member, ReadOnlySpan<char> name)
	{
		if (member is IPropertySymbol { IsIndexer: true })
		{
			return ("this[]", "this");
		}

		if (member is not IMethodSymbol method || !IsOperator(method))
		{
			return default;
		}

		string token = SyntaxFacts.GetText(SyntaxFacts.GetOperatorKind(name.ToString()));
		bool isChecked = name.StartsWith("op_Checked", StringComparison.Ordinal);

		return token is "implicit" or "explicit"
			? (isChecked ? $"{token} operator checked" : $"{token} operator", token)
			: (isChecked ? $"operator checked {token}" : $"operator {token}", token);
	}

	/// <summary>
	/// Determines whether the name of a member contains a text.
	/// </summary>
	/// <param name="member">The member.</param>
	/// <param name="name">The member's simple name.</param>
	/// <param name="text">The text to look for, ignoring case.</param>
	/// <param name="isExact">
	/// <see langword="true"/> if the text is the member's whole name; otherwise, <see langword="false"/>.
	/// </param>
	/// <returns>
	/// <see langword="true"/> if the name contains the text; otherwise, <see langword="false"/>.
	/// </returns>
	private static bool IsMatch(ISymbol member, ReadOnlySpan<char> name, string text, out bool isExact)
	{
		bool isMatch = name.Contains(text, StringComparison.OrdinalIgnoreCase);
		isExact = isMatch && name.Length == text.Length;
		if (!isExact && GetWrittenName(member, name) is (string writtenName, string shortName))
		{
			isMatch = isMatch || writtenName.Contains(text, StringComparison.OrdinalIgnoreCase);
			isExact = writtenName.Equals(text, StringComparison.OrdinalIgnoreCase)
				|| shortName.Equals(text, StringComparison.OrdinalIgnoreCase);
		}

		return isMatch;
	}

	/// <summary>
	/// Determines whether a method is an operator or a conversion.
	/// </summary>
	/// <param name="method">The method.</param>
	/// <returns>
	/// <see langword="true"/> if it is one, or explicitly implements one of an interface; otherwise,
	/// <see langword="false"/>.
	/// </returns>
	private static bool IsOperator(IMethodSymbol method)
	{
		return method.MethodKind switch
		{
			MethodKind.Conversion or MethodKind.UserDefinedOperator => true,
			MethodKind.ExplicitInterfaceImplementation =>
				method.ExplicitInterfaceImplementations is [{ MethodKind: MethodKind.Conversion or MethodKind.UserDefinedOperator }, ..],
			_ => false,
		};
	}

	/// <summary>
	/// Represents a type that declares members that a search found, with everything that is the same for all of them.
	/// </summary>
	private sealed class DeclaringType
	{
		/// <summary>
		/// Gets the type's name in the format of results.
		/// </summary>
		/// <value>The name.</value>
		public string Name { get; }

		/// <summary>
		/// Gets the project that declares the type.
		/// </summary>
		/// <value>The project.</value>
		public ProjectKey Project { get; }

		/// <summary>
		/// Gets the source file that the identities of the type and its members need.
		/// </summary>
		/// <value>The path of the file, or <see langword="null"/> if they don't need one.</value>
		public string? SourceFile { get; }

		/// <summary>
		/// Initializes a new <see cref="DeclaringType"/> instance for a type that a project declares.
		/// </summary>
		/// <param name="project">The project.</param>
		/// <param name="name">The type's name in the format of results.</param>
		/// <param name="sourceFile">The source file that the type's identity needs, if any.</param>
		public DeclaringType(ProjectKey project, string name, string? sourceFile)
		{
			this.Name = name;
			this.Project = project;
			this.SourceFile = sourceFile;
		}
	}

	/// <summary>
	/// Represents a member whose name matches a search, with what decides its place in the results.
	/// </summary>
	private sealed class FoundMember : IComparable<FoundMember>
	{
		private readonly bool _isExact;
		private readonly ReadOnlyMemory<char> _name;

		/// <summary>
		/// Gets the member's documentation comment ID.
		/// </summary>
		/// <remarks>
		/// It is only created when it is needed, which it isn't for most of the members that don't end up in the results.
		/// </remarks>
		/// <value>The ID. Every member that source can declare has one.</value>
		public string DocumentationId => field ??= this.Member.GetDocumentationCommentId()!;

		/// <summary>
		/// Gets the member.
		/// </summary>
		/// <value>The member.</value>
		public ISymbol Member { get; }

		/// <summary>
		/// Gets the type that declares the member.
		/// </summary>
		/// <value>The type, which is the one around the extension block for an extension member.</value>
		public DeclaringType Type { get; }

		/// <summary>
		/// Initializes a new <see cref="FoundMember"/> instance for a member of a type.
		/// </summary>
		/// <param name="type">The type.</param>
		/// <param name="member">The member.</param>
		/// <param name="name">The member's simple name.</param>
		/// <param name="isExact">Whether the search text is the member's whole name.</param>
		public FoundMember(DeclaringType type, ISymbol member, ReadOnlyMemory<char> name, bool isExact)
		{
			_isExact = isExact;
			_name = name;
			this.Member = member;
			this.Type = type;
		}

		/// <summary>
		/// Compares this member with one that nothing but its name is known about yet.
		/// </summary>
		/// <param name="isExact">Whether the search text is the other member's whole name.</param>
		/// <param name="name">The other member's simple name.</param>
		/// <returns>
		/// A negative number if this member comes first, a positive number if it comes last, or zero if the names don't decide.
		/// </returns>
		public int CompareName(bool isExact, ReadOnlySpan<char> name)
		{
			int result = isExact.CompareTo(_isExact);

			return result != 0 ? result : _name.Span.SequenceCompareTo(name);
		}

		/// <summary>
		/// Compares this member with another one by their places in the results.
		/// </summary>
		/// <param name="other">The other member.</param>
		/// <returns>A negative number if this member comes first, a positive number if it comes last, or zero.</returns>
		public int CompareTo(FoundMember? other)
		{
			if (other is null)
			{
				return 1;
			}

			int result = this.CompareName(other._isExact, other._name.Span);
			if (result == 0)
			{
				result = string.CompareOrdinal(this.Type.Name, other.Type.Name);
			}

			if (result == 0)
			{
				result = string.CompareOrdinal(this.DocumentationId, other.DocumentationId);
			}

			if (result == 0)
			{
				result = this.Type.Project.CompareTo(other.Type.Project);
			}

			// File-local types in the same project can share a name.
			if (result == 0)
			{
				result = string.CompareOrdinal(this.Type.SourceFile, other.Type.SourceFile);
			}

			// Anything else that is still the same is declared twice, which is a compile error.
			return result != 0 ? result : CompareLocations(this.Member.Locations[0], other.Member.Locations[0]);
		}

		/// <summary>
		/// Compares two places in source by file and position.
		/// </summary>
		/// <param name="x">The first place.</param>
		/// <param name="y">The second place.</param>
		/// <returns>A negative number if the first place comes first, a positive number if it comes last, or zero.</returns>
		private static int CompareLocations(Location x, Location y)
		{
			int result = string.CompareOrdinal(x.SourceTree?.FilePath, y.SourceTree?.FilePath);

			return result != 0 ? result : x.SourceSpan.Start.CompareTo(y.SourceSpan.Start);
		}
	}
}
