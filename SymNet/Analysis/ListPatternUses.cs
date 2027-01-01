using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace SymNet.Analysis;

/// <summary>
/// Determines which of the members that the compiler chooses for a list pattern the code really uses.
/// </summary>
/// <remarks>
/// <para>
/// For every list pattern, the compiler chooses a <c>Length</c> or <c>Count</c> property and an indexer, and for every part
/// that <c>..</c> captures, something to slice with. The code only calls them as far as it has to. <c>[_, ..]</c> reads the
/// length but no element, and <c>[..]</c> doesn't use anything. The pattern still depends on all of these members, because
/// the compiler needs them to apply it to the type.
/// </para>
/// <para>
/// This says what a pattern needs by itself, and not what happens when the code runs. The compiler can leave out more when it
/// can prove a result, such as for <c>[&gt; 1 or &lt;= 1]</c>, or when an earlier case of the same <see langword="switch"/>
/// already read a value.
/// </para>
/// </remarks>
internal static class ListPatternUses
{
	/// <summary>
	/// Represents what the code has to know about a value to decide whether it matches a pattern.
	/// </summary>
	private enum Need
	{
		/// <summary>
		/// Nothing, because every value matches.
		/// </summary>
		Nothing,

		/// <summary>
		/// Only the length. For a slice, that follows from the length of what it is a part of.
		/// </summary>
		Length,

		/// <summary>
		/// The value itself.
		/// </summary>
		Value,
	}

	/// <summary>
	/// Determines whether the code reads an element.
	/// </summary>
	/// <param name="list">The list pattern.</param>
	/// <returns><see langword="true"/> if it does; otherwise, <see langword="false"/>.</returns>
	public static bool ReadsElement(IListPatternOperation list)
	{
		foreach (IPatternOperation pattern in list.Patterns)
		{
			if (pattern is not ISlicePatternOperation && GetNeed(pattern, isSlice: false) == Need.Value)
			{
				return IsEvaluated(list);
			}
		}

		return false;
	}

	/// <summary>
	/// Determines whether the code reads the length.
	/// </summary>
	/// <param name="list">The list pattern.</param>
	/// <returns><see langword="true"/> if it does; otherwise, <see langword="false"/>.</returns>
	public static bool ReadsLength(IListPatternOperation list)
	{
		// The length of a slice follows from the one that the outer pattern reads, so only its elements can make this necessary.
		Need need = GetListNeed(list);

		return (need == Need.Value || (need == Need.Length && !IsForSlice(list))) && IsEvaluated(list);
	}

	/// <summary>
	/// Determines whether the code creates a slice.
	/// </summary>
	/// <param name="list">The list pattern.</param>
	/// <param name="slice">The part of <paramref name="list"/> that starts with <c>..</c>.</param>
	/// <returns><see langword="true"/> if it does; otherwise, <see langword="false"/>.</returns>
	public static bool TakesSlice(IListPatternOperation list, ISlicePatternOperation slice)
	{
		return GetNeed(slice, isSlice: false) == Need.Value && IsEvaluated(list);
	}

	/// <summary>
	/// Gets what the code has to know about a list to match it with the parts of a list pattern.
	/// </summary>
	/// <param name="list">The list pattern.</param>
	/// <returns>What it needs, apart from whether the list is <see langword="null"/>.</returns>
	private static Need GetListNeed(IListPatternOperation list)
	{
		// Without .. in it, the pattern only matches one length. With it, there is a minimum if it has any other part.
		Need need = list.Patterns is [ISlicePatternOperation] ? Need.Nothing : Need.Length;
		foreach (IPatternOperation pattern in list.Patterns)
		{
			need = Max(need, GetNeed(pattern, isSlice: false));
		}

		return need;
	}

	/// <summary>
	/// Gets what the code has to know about a value to match it with a pattern.
	/// </summary>
	/// <param name="pattern">The pattern.</param>
	/// <param name="isSlice">
	/// <see langword="true"/> if the value is a slice, which the compiler assumes to have the right length and not to be
	/// <see langword="null"/>; otherwise, <see langword="false"/>.
	/// </param>
	/// <returns>What it needs.</returns>
	private static Need GetNeed(IPatternOperation pattern, bool isSlice)
	{
		switch (pattern)
		{
			case IDiscardPatternOperation or IDeclarationPatternOperation { MatchesNull: true, DeclaredSymbol: null }:
				return Need.Nothing;
			case ISlicePatternOperation slice:
				return slice.Pattern is null ? Need.Nothing : GetNeed(slice.Pattern, isSlice: true);
			case INegatedPatternOperation negated:
				return GetNeed(negated.Pattern, isSlice);
			case IBinaryPatternOperation binary:
				Need left = GetNeed(binary.LeftPattern, isSlice);
				Need right = GetNeed(binary.RightPattern, isSlice);

				// If one side of an or matches everything, the other one makes no difference.
				return binary.OperatorKind == BinaryOperatorKind.Or && (left == Need.Nothing || right == Need.Nothing)
					? Need.Nothing
					: Max(left, right);
			case ITypePatternOperation or IDeclarationPatternOperation { DeclaredSymbol: null }:
				return NeedsTypeCheck(pattern, isSlice) ? Need.Value : Need.Nothing;
			case IRecursivePatternOperation { DeclaredSymbol: null } recursive:
				Need parts = NeedsTypeCheck(pattern, isSlice) ? Need.Value : Need.Nothing;
				foreach (IPatternOperation part in recursive.DeconstructionSubpatterns)
				{
					parts = Max(parts, GetNeed(part, isSlice: false));
				}

				foreach (IPropertySubpatternOperation part in recursive.PropertySubpatterns)
				{
					parts = Max(parts, GetNeed(part.Pattern, isSlice: false));
				}

				return parts == Need.Nothing ? Need.Nothing : Need.Value;
			case IListPatternOperation { DeclaredSymbol: null } list:
				Need need = NeedsTypeCheck(pattern, isSlice) ? Need.Value : GetListNeed(list);

				return isSlice || need == Need.Nothing ? need : Need.Value;
			default:
				return Need.Value;
		}
	}

	/// <summary>
	/// Determines whether the code matches anything with a list pattern at all.
	/// </summary>
	/// <param name="list">The list pattern.</param>
	/// <returns>
	/// <see langword="false"/> if it is inside another list pattern that doesn't need the value that this one is for;
	/// otherwise, <see langword="true"/>.
	/// </returns>
	private static bool IsEvaluated(IListPatternOperation list)
	{
		for (IOperation current = list; current.Parent is IPatternOperation or IPropertySubpatternOperation; current = current.Parent)
		{
			if (current.Parent is IListPatternOperation && GetNeed((IPatternOperation)current, isSlice: false) != Need.Value)
			{
				return false;
			}
		}

		return true;
	}

	/// <summary>
	/// Determines whether a list pattern is for a slice that another list pattern takes.
	/// </summary>
	/// <param name="list">The list pattern.</param>
	/// <returns><see langword="true"/> if it is; otherwise, <see langword="false"/>.</returns>
	private static bool IsForSlice(IListPatternOperation list)
	{
		IOperation? parent = list.Parent;
		while (parent is IBinaryPatternOperation or INegatedPatternOperation)
		{
			parent = parent.Parent;
		}

		return parent is ISlicePatternOperation;
	}

	/// <summary>
	/// Gets the greater of two needs.
	/// </summary>
	/// <param name="first">The first one.</param>
	/// <param name="second">The second one.</param>
	/// <returns>The one that includes the other.</returns>
	private static Need Max(Need first, Need second)
	{
		return first > second ? first : second;
	}

	/// <summary>
	/// Determines whether a value can have the wrong type for a pattern, or be <see langword="null"/>.
	/// </summary>
	/// <param name="pattern">The pattern.</param>
	/// <param name="isSlice">
	/// <see langword="true"/> if the compiler assumes that the value isn't <see langword="null"/>; otherwise,
	/// <see langword="false"/>.
	/// </param>
	/// <returns><see langword="true"/> if it can; otherwise, <see langword="false"/>.</returns>
	private static bool NeedsTypeCheck(IPatternOperation pattern, bool isSlice)
	{
		if (!isSlice
			&& (!pattern.InputType.IsValueType || pattern.InputType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T))
		{
			return true;
		}

		// Everything has the type of its own base class, for example.
		return !SymbolEqualityComparer.Default.Equals(pattern.InputType, pattern.NarrowedType)
			&& pattern.SemanticModel?.Compilation.ClassifyCommonConversion(pattern.InputType, pattern.NarrowedType)
				is not { IsImplicit: true, IsUserDefined: false };
	}
}
