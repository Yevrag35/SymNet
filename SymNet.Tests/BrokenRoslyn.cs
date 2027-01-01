using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;
using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Represents a way that a new version of Roslyn can stop being compatible with an accessor.
/// </summary>
public enum RoslynChange
{
	/// <summary>
	/// A member is gone, or has another signature.
	/// </summary>
	LostMember,

	/// <summary>
	/// A type is gone, or has another name.
	/// </summary>
	LostType,

	/// <summary>
	/// A type is a struct instead of a class.
	/// </summary>
	StructType,
}

/// <summary>
/// Provides access to the internals of Roslyn that fails the way it would after an incompatible upgrade.
/// </summary>
/// <remarks>
/// The accessors are real, but Roslyn doesn't have what they refer to. The runtime decides which exception that causes.
/// They are marked <see langword="safe"/> because it throws that exception before anything reads or writes memory.
/// </remarks>
internal static class BrokenRoslyn
{
	public static RoslynInternals Create(RoslynChange change)
	{
		return new RoslynInternals
		{
			GeneratorRunAccessor = (_, _) =>
			{
				Fail(change);

				return ValueTask.FromResult<GeneratorDriverRunResult?>(null);
			},
			IsWrittenToAccessor = _ =>
			{
				Fail(change);

				return false;
			},
			MemberReferencesAccessor = (_, _, _) =>
			{
				Fail(change);

				return Task.FromResult(ImmutableArray<ReferencedSymbol>.Empty);
			},
			ReadErrorAccessor = (_, _) =>
			{
				Fail(change);

				return Task.FromResult<string?>(null);
			},
		};
	}

	private static void Fail(RoslynChange change)
	{
		ReferenceLocation reference = default;
		_ = change switch
		{
			RoslynChange.LostMember => GetLostMember(ref reference),
			RoslynChange.LostType => GetLostType(ref reference),
			RoslynChange.StructType => GetStruct(ref reference),
			_ => throw new ArgumentOutOfRangeException(nameof(change)),
		};
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_LostMember")]
	private static extern safe object GetLostMember(ref ReferenceLocation reference);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_SymbolUsageInfo")]
	[return: UnsafeAccessorType("Microsoft.CodeAnalysis.LostType, Microsoft.CodeAnalysis.Workspaces")]
	private static extern safe object GetLostType(ref ReferenceLocation reference);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_SymbolUsageInfo")]
	[return: UnsafeAccessorType("Microsoft.CodeAnalysis.SymbolUsageInfo, Microsoft.CodeAnalysis.Workspaces")]
	private static extern safe object GetStruct(ref ReferenceLocation reference);
}
