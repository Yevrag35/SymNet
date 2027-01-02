using Microsoft.CodeAnalysis;

namespace SymNet.Analysis;

/// <summary>
/// Provides names of types that stay short, however many type arguments are inside each other.
/// </summary>
/// <remarks>
/// With <c>Dictionary&lt;T, T&gt;</c> at each level of a hierarchy, the full name doubles each time and has millions of characters
/// after 20 levels. So nothing here creates one before it is known to be short.
/// </remarks>
internal static class TypeNames
{
	private static readonly SymbolDisplayFormat s_format = new(
		typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
		genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
		miscellaneousOptions: SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
			| SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

	/// <summary>
	/// Compares two types or members that only differ in the type arguments around them.
	/// </summary>
	/// <param name="x">The first type or member.</param>
	/// <param name="y">The second type or member, which has the same definition.</param>
	/// <returns>A negative number if the first one comes first, a positive number if it comes last, or zero.</returns>
	public static int CompareArguments(ISymbol x, ISymbol y)
	{
		INamedTypeSymbol xType = x as INamedTypeSymbol ?? x.ContainingType;
		INamedTypeSymbol yType = y as INamedTypeSymbol ?? y.ContainingType;
		bool isLong = HasLongArgument(xType);
		int result = isLong.CompareTo(HasLongArgument(yType));

		return result != 0 ? result
			: isLong ? Compare(xType, yType)
			: string.CompareOrdinal(x.ToDisplayString(), y.ToDisplayString());
	}

	/// <summary>
	/// Gets the name of a type in the form that a text has it in.
	/// </summary>
	/// <param name="type">The type.</param>
	/// <param name="isAbbreviated">
	/// Gets whether the name has <c>...</c> in the place of something, because it would have more than
	/// <see cref="DocumentationLimits.MAX_TYPE_NAME_LENGTH"/> characters. Different types can have the same name then.
	/// </param>
	/// <returns>The name with its type arguments, but without namespaces.</returns>
	public static string GetName(ITypeSymbol type, out bool isAbbreviated)
	{
		int remaining = DocumentationLimits.MAX_TYPE_NAME_LENGTH;
		if (TryCount(type, ref remaining))
		{
			string name = type.ToDisplayString(s_format);
			if (name.Length <= DocumentationLimits.MAX_TYPE_NAME_LENGTH)
			{
				isAbbreviated = false;

				return name;
			}
		}

		isAbbreviated = true;

		return Abbreviate(type);
	}

	/// <summary>
	/// Creates a short name for a type whose full one is too long.
	/// </summary>
	/// <param name="type">The type.</param>
	/// <returns>The name, such as <c>Dictionary&lt;...&gt;</c> or <c>Dictionary&lt;...&gt;[]</c>.</returns>
	private static string Abbreviate(ITypeSymbol type)
	{
		string name = type switch
		{
			INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [INamedTypeSymbol value] }
				=> $"{Abbreviate(value)}?",
			INamedTypeSymbol { IsTupleType: true } => "(...)",
			INamedTypeSymbol { IsGenericType: true } => $"{type.Name}<...>",
			IArrayTypeSymbol { ElementType: not IArrayTypeSymbol } array
				=> $"{Abbreviate(array.ElementType)}[{new string(',', array.Rank - 1)}]",
			_ => "...",
		};

		return type is { IsReferenceType: true, NullableAnnotation: NullableAnnotation.Annotated } ? $"{name}?" : name;
	}

	/// <summary>
	/// Compares two types without creating their names, unless their definitions are different.
	/// </summary>
	/// <param name="x">The first type.</param>
	/// <param name="y">The second type.</param>
	/// <returns>A negative number if the first one comes first, a positive number if it comes last, or zero.</returns>
	private static int Compare(ITypeSymbol x, ITypeSymbol y)
	{
		if (ReferenceEquals(x, y))
		{
			return 0;
		}

		if (x is IArrayTypeSymbol || !SymbolEqualityComparer.Default.Equals(x.OriginalDefinition, y.OriginalDefinition))
		{
			int result = string.CompareOrdinal(GetKey(x), GetKey(y));
			if (result != 0)
			{
				return result;
			}
		}

		if (x is IArrayTypeSymbol xArray && y is IArrayTypeSymbol yArray)
		{
			return Compare(xArray.ElementType, yArray.ElementType);
		}

		if (x is not INamedTypeSymbol xNamed || y is not INamedTypeSymbol yNamed)
		{
			return 0;
		}

		if (xNamed.ContainingType is INamedTypeSymbol xOuter
			&& yNamed.ContainingType is INamedTypeSymbol yOuter
			&& Compare(xOuter, yOuter) is int outer and not 0)
		{
			return outer;
		}

		for (int i = 0; i < xNamed.TypeArguments.Length && i < yNamed.TypeArguments.Length; i++)
		{
			if (Compare(xNamed.TypeArguments[i], yNamed.TypeArguments[i]) is int argument and not 0)
			{
				return argument;
			}
		}

		return 0;
	}

	/// <summary>
	/// Gets what tells a type apart from others without its type arguments or its elements.
	/// </summary>
	/// <param name="type">The type.</param>
	/// <returns>The name of its definition with the namespace, or the brackets of an array.</returns>
	private static string GetKey(ITypeSymbol type)
	{
		return type is IArrayTypeSymbol array
			? $"[{new string(',', array.Rank - 1)}]"
			: type.OriginalDefinition.ToDisplayString();
	}

	/// <summary>
	/// Determines whether a type or one around it has a type argument whose name is too long.
	/// </summary>
	/// <param name="type">The type.</param>
	/// <returns><see langword="true"/> if there is one; otherwise, <see langword="false"/>.</returns>
	private static bool HasLongArgument(INamedTypeSymbol type)
	{
		for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
		{
			foreach (ITypeSymbol argument in current.TypeArguments)
			{
				int remaining = DocumentationLimits.MAX_TYPE_NAME_LENGTH;
				if (!TryCount(argument, ref remaining))
				{
					return true;
				}
			}
		}

		return false;
	}

	/// <summary>
	/// Counts the characters that the name of a type has at least, until there are too many.
	/// </summary>
	/// <remarks>
	/// Each type counts for one or more, so this never looks at more types than there are characters left. A name that passes can
	/// still be a few times longer, because a keyword such as <c>string</c> only counts as one character.
	/// </remarks>
	/// <param name="type">The type.</param>
	/// <param name="remaining">The number of characters that are left.</param>
	/// <returns><see langword="true"/> if the name can fit; otherwise, <see langword="false"/>.</returns>
	private static bool TryCount(ITypeSymbol type, ref int remaining)
	{
		bool hasName = type is { SpecialType: SpecialType.None, Name.Length: > 0 } and not INamedTypeSymbol { IsTupleType: true };
		remaining -= hasName ? type.Name.Length : 1;
		if (remaining < 0)
		{
			return false;
		}

		switch (type)
		{
			case IArrayTypeSymbol array:
				remaining--;

				return TryCount(array.ElementType, ref remaining);

			case IPointerTypeSymbol pointer:
				return TryCount(pointer.PointedAtType, ref remaining);

			case IFunctionPointerTypeSymbol { Signature: IMethodSymbol signature }:
				foreach (IParameterSymbol parameter in signature.Parameters)
				{
					if (!TryCount(parameter.Type, ref remaining))
					{
						return false;
					}
				}

				return TryCount(signature.ReturnType, ref remaining);

			case INamedTypeSymbol named:
				foreach (ITypeSymbol argument in named.TypeArguments)
				{
					// There is a bracket or a comma in front of each one, and a bracket or a space behind it.
					remaining -= named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ? 0 : 2;
					if (!TryCount(argument, ref remaining))
					{
						return false;
					}
				}

				return true;

			default:
				return true;
		}
	}
}
