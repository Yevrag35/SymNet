using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using SymNet.Buffers;

namespace SymNet.Analysis;

/// <summary>
/// Represents a type or a member that the documentation in one answer refers to or comes from, and how the answer names it.
/// </summary>
/// <remarks>
/// <para>
/// Every cref to the same symbol in an answer shares one instance, so the symbol has the same name everywhere, and two crefs mean
/// the same if they have the same instance. The names are only final after <see cref="Distinguish"/> was called for all instances
/// that would have the same one.
/// </para>
/// <para>
/// An instance refers to symbols, so it must not become part of a result.
/// </para>
/// </remarks>
internal sealed class CrefTarget
{
	/// <summary>
	/// The number of characters that fit on the stack, which is enough for most names.
	/// </summary>
	private const int STACK_LENGTH = 128;

	private static readonly SymbolDisplayFormat s_fullFormat = new(
		typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
		genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters);

	private static readonly SymbolDisplayFormat s_fullParameterFormat =
		s_fullFormat.WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

	private static readonly SymbolDisplayFormat s_shortParameterFormat = new(
		typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
		genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
		miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

	// From the shortest to the longest. The last one tells everything apart.
	private static readonly NameParts[] s_additions =
	[
		NameParts.Parameters,
		NameParts.Parameters | NameParts.Namespace,
		NameParts.Place,
		NameParts.Parameters | NameParts.Place,
		NameParts.Parameters | NameParts.Namespace | NameParts.Place,
	];

	private readonly INamedTypeSymbol _documentedType;
	private readonly string _place;
	private readonly string? _sharedName;
	private string? _name;
	private NameParts _parts;

	/// <summary>
	/// Gets everything that the cref can mean.
	/// </summary>
	/// <value>
	/// The candidates in a fixed order, or <see langword="null"/> if the cref isn't ambiguous.
	/// </value>
	public IReadOnlyList<ReferenceCandidate>? Candidates { get; }

	/// <summary>
	/// Gets the documentation comment ID of the symbol.
	/// </summary>
	/// <value>The ID, which is empty if the cref is ambiguous.</value>
	public string DocumentationId { get; } = "";

	/// <summary>
	/// Gets the name that says which type this is without any context.
	/// </summary>
	/// <value>
	/// The name with its namespace, or only the name that the candidates share if the cref is ambiguous. Each call creates a new
	/// string.
	/// </value>
	public string FullName => this.GetName(_parts | NameParts.Parameters | NameParts.Namespace);

	/// <summary>
	/// Gets the identity of the symbol.
	/// </summary>
	/// <value>
	/// The identity, or <see langword="null"/> if the cref is ambiguous or the symbol isn't written in the source of the solution.
	/// </value>
	public SymbolIdentity? Id { get; }

	/// <summary>
	/// Gets a value that indicates whether the compiler had several symbols to choose from.
	/// </summary>
	/// <value><see langword="true"/> if it did; otherwise, <see langword="false"/>.</value>
	[MemberNotNullWhen(false, nameof(Symbol))]
	[MemberNotNullWhen(true, nameof(Candidates))]
	public bool IsAmbiguous => this.Symbol is null;

	/// <summary>
	/// Gets a value that indicates whether the answer lists this as a reference if its text mentions it.
	/// </summary>
	/// <value>
	/// <see langword="true"/> if there is an ID that a tool accepts; otherwise, <see langword="false"/>.
	/// </value>
	public bool IsListed { get; }

	/// <summary>
	/// Gets the name that the text uses.
	/// </summary>
	/// <value>
	/// The short name with whatever it needs to be different from the others, or the full name if <see cref="UseShortName"/> wasn't
	/// called.
	/// </value>
	public string Name => _name ??= this.GetName(_parts);

	/// <summary>
	/// Gets the symbol that the cref refers to.
	/// </summary>
	/// <value>
	/// The definition of the type or the member, as one of the projects sees it, or <see langword="null"/> if the cref is ambiguous.
	/// </value>
	public ISymbol? Symbol { get; }

	/// <summary>
	/// Initializes a new <see cref="CrefTarget"/> instance for a cref with one meaning.
	/// </summary>
	/// <param name="symbol">The definition of the type or the member.</param>
	/// <param name="documentationId">The documentation comment ID of <paramref name="symbol"/>.</param>
	/// <param name="id">The identity, if the symbol is written in the source of the solution.</param>
	/// <param name="place">The file, the project, or the assembly that tells it apart from one with the same ID.</param>
	/// <param name="documentedType">The type that the answer is about, whose members are named without it.</param>
	public CrefTarget(ISymbol symbol, string documentationId, SymbolIdentity? id, string place, INamedTypeSymbol documentedType)
	{
		_documentedType = documentedType;
		_parts = NameParts.Parameters | NameParts.Namespace;
		_place = place;
		this.DocumentationId = documentationId;
		this.Id = id;
		this.IsListed = id is not null;
		this.Symbol = symbol;
	}

	/// <summary>
	/// Initializes a new <see cref="CrefTarget"/> instance for an ambiguous cref.
	/// </summary>
	/// <param name="symbols">The definitions of the types or members that it can mean.</param>
	/// <param name="candidates">The same ones as they appear in results.</param>
	/// <param name="isListed">Whether the solution declares any of them.</param>
	/// <param name="documentedType">The type that the answer is about, whose members are named without it.</param>
	public CrefTarget(
		ReadOnlySpan<ISymbol> symbols,
		IReadOnlyList<ReferenceCandidate> candidates,
		bool isListed,
		INamedTypeSymbol documentedType)
	{
		_documentedType = documentedType;
		_place = "";
		_sharedName = Format(symbols[0], NameParts.None, documentedType, place: null);
		foreach (ISymbol symbol in symbols[1..])
		{
			if (Format(symbol, NameParts.None, documentedType, place: null) != _sharedName)
			{
				// They are in different types or have different type parameters, and the cref names neither.
				_sharedName = symbol.Name;
				break;
			}
		}

		this.Candidates = candidates;
		this.IsListed = isListed;
	}

	/// <summary>
	/// Gives targets that would have the same name different ones.
	/// </summary>
	/// <remarks>
	/// All of them get the same additions, so that two overloads both have their parameter types. An ambiguous one keeps its name,
	/// because anything else would say which candidate is meant.
	/// </remarks>
	/// <param name="targets">All targets of an answer that have the same name.</param>
	public static void Distinguish(OneOrListOf<CrefTarget> targets)
	{
		HashSet<string> names = new(StringComparer.Ordinal);
		foreach (NameParts addition in s_additions)
		{
			names.Clear();
			foreach (CrefTarget target in targets)
			{
				if (target.IsAmbiguous)
				{
					_ = names.Add(target.Name);
				}
			}

			bool areDifferent = true;
			foreach (CrefTarget target in targets)
			{
				areDifferent &= target.IsAmbiguous || names.Add(target.GetName(target._parts | addition));
			}

			if (areDifferent || addition == s_additions[^1])
			{
				foreach (CrefTarget target in targets)
				{
					target._parts |= addition;
					target._name = null;
				}

				return;
			}
		}
	}

	/// <summary>
	/// Makes the short name the one to use, because the answer names this as something other than the type of an exception.
	/// </summary>
	/// <remarks>
	/// Call this before <see cref="Distinguish"/>.
	/// </remarks>
	public void UseShortName()
	{
		if (_parts != NameParts.None)
		{
			_name = null;
			_parts = NameParts.None;
		}
	}

	/// <summary>
	/// Appends the name of a member, without the type that declares it.
	/// </summary>
	/// <param name="text">The text to append to.</param>
	/// <param name="member">The member.</param>
	/// <param name="container">The type that declares it.</param>
	/// <param name="parts">What the name has to contain.</param>
	private static void AppendMember(ref SpanStringBuilder text, ISymbol member, INamedTypeSymbol container, NameParts parts)
	{
		IMethodSymbol? method = member as IMethodSymbol;
		ImmutableArray<IParameterSymbol> parameters = method?.Parameters ?? (member as IPropertySymbol)?.Parameters ?? [];
		bool isIndexer = member is IPropertySymbol { IsIndexer: true };
		bool hasParameters = (parts & NameParts.Parameters) != 0;
		text.Append(isIndexer ? "this"
			: method?.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor ? container.Name
			: member.Name);
		AppendTypeParameters(ref text, method?.TypeParameters ?? []);
		if (!isIndexer && (method is null || !hasParameters))
		{
			return;
		}

		text.Append(isIndexer ? '[' : '(');
		if (hasParameters)
		{
			AppendParameters(ref text, parameters, GetParameterFormat(parts));
		}

		text.Append(isIndexer ? ']' : ')');
		if (method?.MethodKind == MethodKind.Conversion)
		{
			// Conversions can differ in nothing but the type that they return. Documentation IDs have it in the same form.
			text.Append('~');
			text.Append(method.ReturnType.ToDisplayString(GetParameterFormat(parts)));
		}
	}

	/// <summary>
	/// Appends the types of parameters, with what else can make two overloads different.
	/// </summary>
	/// <param name="text">The text to append to.</param>
	/// <param name="parameters">The parameters.</param>
	/// <param name="format">The format of their types.</param>
	private static void AppendParameters(
		ref SpanStringBuilder text,
		ImmutableArray<IParameterSymbol> parameters,
		SymbolDisplayFormat format)
	{
		for (int i = 0; i < parameters.Length; i++)
		{
			if (i > 0)
			{
				text.Append(", ");
			}

			text.Append(parameters[i].RefKind switch
			{
				RefKind.Ref => "ref ",
				RefKind.Out => "out ",
				RefKind.In => "in ",
				RefKind.RefReadOnlyParameter => "ref readonly ",
				_ => "",
			});
			text.Append(parameters[i].Type.ToDisplayString(format));
		}
	}

	/// <summary>
	/// Appends the name of a type.
	/// </summary>
	/// <param name="text">The text to append to.</param>
	/// <param name="type">The type.</param>
	/// <param name="parts">What the name has to contain.</param>
	private static void AppendType(ref SpanStringBuilder text, INamedTypeSymbol type, NameParts parts)
	{
		if ((parts & NameParts.Namespace) != 0)
		{
			text.Append(type.ToDisplayString(s_fullFormat));

			return;
		}

		text.Append(type.Name);
		AppendTypeParameters(ref text, type.TypeParameters);
	}

	/// <summary>
	/// Appends the names of type parameters in angle brackets.
	/// </summary>
	/// <param name="text">The text to append to.</param>
	/// <param name="typeParameters">The type parameters. Nothing is appended if there are none.</param>
	private static void AppendTypeParameters(ref SpanStringBuilder text, ImmutableArray<ITypeParameterSymbol> typeParameters)
	{
		for (int i = 0; i < typeParameters.Length; i++)
		{
			text.Append(i == 0 ? "<" : ", ");
			text.Append(typeParameters[i].Name);
		}

		if (typeParameters.Length > 0)
		{
			text.Append('>');
		}
	}

	/// <summary>
	/// Creates the name of a type or a member.
	/// </summary>
	/// <param name="symbol">The definition of the type or the member.</param>
	/// <param name="parts">What the name has to contain.</param>
	/// <param name="documentedType">The type whose members only have it in their name if that contains a namespace.</param>
	/// <param name="place">The file, the project, or the assembly to add, if any.</param>
	/// <returns>The name.</returns>
	private static string Format(ISymbol symbol, NameParts parts, INamedTypeSymbol documentedType, string? place)
	{
		SpanStringBuilder text = new(stackalloc char[STACK_LENGTH]);
		try
		{
			if (symbol is INamedTypeSymbol type)
			{
				AppendType(ref text, type, parts);
			}
			else
			{
				// An extension block is a type for Roslyn, but doesn't have a name.
				INamedTypeSymbol container = symbol.ContainingType;
				container = container.TypeKind == TypeKind.Extension ? container.ContainingType : container;

				// The name of the type alone would mean the type, so a constructor always has both.
				if ((parts & NameParts.Namespace) != 0
					|| symbol is IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor }
					|| !SymbolEqualityComparer.Default.Equals(container, documentedType))
				{
					AppendType(ref text, container, parts);
					text.Append('.');
				}

				AppendMember(ref text, symbol, container, parts);
			}

			if (place is not null)
			{
				text.Append(" (");
				text.Append(place);
				text.Append(')');
			}

			return text.ToString();
		}
		finally
		{
			text.Dispose();
		}
	}

	/// <summary>
	/// Gets the format of the types of parameters.
	/// </summary>
	/// <param name="parts">What the name has to contain.</param>
	/// <returns>The format, which has namespaces if the name has them.</returns>
	private static SymbolDisplayFormat GetParameterFormat(NameParts parts)
	{
		return (parts & NameParts.Namespace) != 0 ? s_fullParameterFormat : s_shortParameterFormat;
	}

	/// <summary>
	/// Creates the name with specific parts.
	/// </summary>
	/// <param name="parts">What the name has to contain.</param>
	/// <returns>The name, or the one that the candidates share if the cref is ambiguous.</returns>
	private string GetName(NameParts parts)
	{
		return this.Symbol is null
			? _sharedName!
			: Format(this.Symbol, parts, _documentedType, (parts & NameParts.Place) != 0 ? _place : null);
	}

	/// <summary>
	/// Represents what a name contains besides the names of a member and the type that declares it.
	/// </summary>
	[Flags]
	private enum NameParts
	{
		/// <summary>
		/// Nothing else.
		/// </summary>
		None = 0,

		/// <summary>
		/// The types of the parameters, which also tell two conversions apart by what they return.
		/// </summary>
		Parameters = 1,

		/// <summary>
		/// The namespace and the types around it, also for the types of the parameters.
		/// </summary>
		Namespace = 2,

		/// <summary>
		/// The file, the project, or the assembly, for symbols that differ in nothing else.
		/// </summary>
		Place = 4,
	}
}
