using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Writes search results for implementations and derived classes in a form that is easy to compare, with everything that
/// tells types with the same name apart.
/// </summary>
internal static class ImplementationText
{
	public static string[] Describe(ImplementationsResult result)
	{
		return [.. result.Implementations.Select(static implementation => $"{Describe(implementation.Type)}: {DescribeWays(implementation)}")];
	}

	private static string Describe(TypeSummary type)
	{
		return $"{type.Name} ({type.Id.Project.TargetFramework}){(type.Id.SourceFile is string file ? $" in {file}" : "")}";
	}

	// A result with neither of these would contradict itself, so it gets a text that no test expects.
	private static string DescribeWays(ImplementationSummary implementation)
	{
		string inherited = string.Join(", ", implementation.InheritedFrom.Select(Describe));

		return (implementation.IsDirect, inherited.Length > 0) switch
		{
			(true, true) => $"direct, through {inherited}",
			(true, false) => "direct",
			(false, true) => $"through {inherited}",
			(false, false) => "no reason",
		};
	}
}
