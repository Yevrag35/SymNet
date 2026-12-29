using System.Diagnostics;
using System.Reflection;

namespace SymNet.Tests;

/// <summary>
/// Provides the paths of the fixture solutions.
/// </summary>
internal static class FixtureSolutions
{
	private static readonly string s_directory = typeof(FixtureSolutions).Assembly
		.GetCustomAttributes<AssemblyMetadataAttribute>()
		.Single(static attribute => attribute.Key == "FixturesDirectory")
		.Value!;

	public static string Incomplete { get; } = Path.Combine(s_directory, "IncompleteSolution", "IncompleteSolution.slnx");

	public static string Sample { get; } = Path.Combine(s_directory, "SampleSolution", "SampleSolution.slnx");

	public static async Task RestoreAsync(string solutionPath, CancellationToken cancellationToken)
	{
		ProcessStartInfo startInfo = new("dotnet", ["restore", solutionPath])
		{
			RedirectStandardError = true,
			RedirectStandardOutput = true,
		};

		using Process process = Process.Start(startInfo)!;
		Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
		string output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
		await process.WaitForExitAsync(cancellationToken);

		Assert.True(process.ExitCode == 0, $"Restoring '{solutionPath}' failed.\n{output}\n{await error}");
	}
}
