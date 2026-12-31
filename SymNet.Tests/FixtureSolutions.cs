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

	public static string Inheritance { get; } = Path.Combine(s_directory, "InheritanceSolution", "InheritanceSolution.slnx");

	public static string Reference { get; } = Path.Combine(s_directory, "ReferenceSolution", "ReferenceSolution.slnx");

	public static string RepeatedFile { get; } = Path.Combine(s_directory, "RepeatedFileSolution", "RepeatedFileSolution.slnx");

	public static string RepeatedSource { get; } = Path.Combine(s_directory, "RepeatedSourceSolution", "RepeatedSourceSolution.slnx");

	public static string Sample { get; } = Path.Combine(s_directory, "SampleSolution", "SampleSolution.slnx");

	public static string Warning { get; } = Path.Combine(s_directory, "WarningSolution", "WarningSolution.slnx");

	/// <summary>
	/// Copies the sample solution to the test output, so that a test can change it, and restores the copy.
	/// </summary>
	public static async Task<string> CopySampleAsync(string name, CancellationToken cancellationToken)
	{
		string source = Path.GetDirectoryName(Sample)!;
		string target = Path.Combine(AppContext.BaseDirectory, "FixtureCopies", name);
		if (Directory.Exists(target))
		{
			Directory.Delete(target, recursive: true);
		}

		foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
		{
			string relativePath = Path.GetRelativePath(source, file);
			if (relativePath.Split(Path.DirectorySeparatorChar).Any(static part => part is "bin" or "obj"))
			{
				continue;
			}

			string copy = Path.Combine(target, relativePath);
			_ = Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
			File.Copy(file, copy);
		}

		string solutionPath = Path.Combine(target, Path.GetFileName(Sample));
		await RestoreAsync(solutionPath, cancellationToken);

		return solutionPath;
	}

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
