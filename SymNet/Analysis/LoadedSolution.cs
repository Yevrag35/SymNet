using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

namespace SymNet.Analysis;

/// <summary>
/// Represents a solution loaded from disk, along with the Roslyn workspace that owns it.
/// </summary>
/// <remarks>
/// <para>
/// The content is a snapshot. It never changes after loading, even when the files on disk do.
/// </para>
/// <para>
/// Reading from several threads at once is safe, but disposing the instance while a query is using it isn't.
/// </para>
/// </remarks>
public sealed class LoadedSolution : IDisposable
{
	private const string TARGET_FRAMEWORK_OPTION = "build_property.TargetFramework";

	private readonly string _directory;
	private readonly Solution _solution;
	private readonly MSBuildWorkspace _workspace;
	private bool _disposed;

	/// <summary>
	/// Gets the full path of the solution file.
	/// </summary>
	/// <value>The full path of the solution file.</value>
	public string FullPath { get; }

	/// <summary>
	/// Gets the time that loading started.
	/// </summary>
	/// <value>The time that loading started, in UTC.</value>
	public DateTimeOffset LoadedAt { get; }

	/// <summary>
	/// Gets the reasons that results from this solution can be incomplete.
	/// </summary>
	/// <value>The problems found while loading, or an empty list if there are none.</value>
	public IReadOnlyList<LoadProblem> Problems { get; }

	/// <summary>
	/// Gets the Roslyn snapshot of the solution.
	/// </summary>
	/// <value>The immutable snapshot.</value>
	/// <exception cref="ObjectDisposedException">Thrown when this instance has been disposed.</exception>
	public Solution Solution
	{
		get
		{
			ObjectDisposedException.ThrowIf(_disposed, this);

			return _solution;
		}
	}

	/// <summary>
	/// Initializes a new <see cref="LoadedSolution"/> instance that takes ownership of a workspace.
	/// </summary>
	/// <param name="workspace">The workspace to dispose along with this instance.</param>
	/// <param name="solution">The snapshot that the workspace loaded.</param>
	/// <param name="fullPath">The full path of the solution file.</param>
	/// <param name="loadedAt">The time that loading started.</param>
	/// <param name="problems">The problems found while loading.</param>
	private LoadedSolution(
		MSBuildWorkspace workspace,
		Solution solution,
		string fullPath,
		DateTimeOffset loadedAt,
		IReadOnlyList<LoadProblem> problems)
	{
		_workspace = workspace;
		_solution = solution;
		_directory = Path.GetDirectoryName(fullPath)!;
		this.FullPath = fullPath;
		this.LoadedAt = loadedAt;
		this.Problems = problems;
	}

	/// <summary>
	/// Loads a solution from disk.
	/// </summary>
	/// <remarks>
	/// A project that fails to load doesn't make this method throw. It is reported in <see cref="Problems"/> instead,
	/// so that the rest of the solution stays usable.
	/// </remarks>
	/// <param name="solutionPath">The path of the solution file, absolute or relative to the current directory.</param>
	/// <param name="cancellationToken">The token that cancels loading.</param>
	/// <returns>The loaded solution, which the caller must dispose.</returns>
	/// <exception cref="AnalysisException">
	/// Thrown when the solution file doesn't exist or can't be read as a solution.
	/// </exception>
	/// <exception cref="OperationCanceledException">Thrown when loading is canceled.</exception>
	public static async Task<LoadedSolution> LoadAsync(string solutionPath, CancellationToken cancellationToken)
	{
		string fullPath = Path.GetFullPath(solutionPath);
		if (!File.Exists(fullPath))
		{
			throw new AnalysisException($"The solution file '{fullPath}' doesn't exist.");
		}

		DateTimeOffset loadedAt = DateTimeOffset.UtcNow;
		MSBuildWorkspace workspace = MSBuildWorkspace.Create();
		try
		{
			Solution solution = await workspace.OpenSolutionAsync(fullPath, cancellationToken: cancellationToken);

			List<LoadProblem> problems = [];
			foreach (WorkspaceDiagnostic diagnostic in workspace.Diagnostics)
			{
				problems.Add(new LoadProblem(diagnostic.Kind.ToString(), diagnostic.Message));
			}

			LoadedSolution loaded = new(workspace, solution, fullPath, loadedAt, problems);
			await loaded.AddCompileProblemsAsync(problems, cancellationToken);

			return loaded;
		}
		catch (Exception exception)
		{
			workspace.Dispose();

			if (exception is OperationCanceledException)
			{
				throw;
			}

			throw new AnalysisException($"The solution '{fullPath}' couldn't be loaded: {exception.Message}", exception);
		}
	}

	/// <summary>
	/// Releases the workspace and everything it holds in memory.
	/// </summary>
	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}

		_disposed = true;
		_workspace.Dispose();
	}

	/// <summary>
	/// Gets the identity of a project in this solution.
	/// </summary>
	/// <param name="project">The Roslyn project.</param>
	/// <returns>The project's identity.</returns>
	public ProjectIdentity GetIdentity(Project project)
	{
		// The SDK passes the target framework to the compiler as an analyzer option. Project.Name also contains it,
		// but only as display text, and only when the project targets more than one framework.
		_ = project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions
			.TryGetValue(TARGET_FRAMEWORK_OPTION, out string? targetFramework);

		return new ProjectIdentity(
			this.GetRelativePath(project.FilePath ?? project.Name),
			string.IsNullOrEmpty(targetFramework) ? null : targetFramework);
	}

	/// <summary>
	/// Converts a file path to the form used in results.
	/// </summary>
	/// <param name="path">The path to convert.</param>
	/// <returns>
	/// The path relative to the solution's folder, with forward slashes. A path that isn't absolute, such as that of a
	/// source-generated file, is only given forward slashes.
	/// </returns>
	public string GetRelativePath(string path)
	{
		string relativePath = Path.IsPathFullyQualified(path) ? Path.GetRelativePath(_directory, path) : path;

		return relativePath.Replace('\\', '/');
	}

	/// <summary>
	/// Adds a problem for each project whose declarations have compile errors.
	/// </summary>
	/// <remarks>
	/// Roslyn doesn't report a missing NuGet package as a load problem. The project loads without the reference, and
	/// each type that depends on it quietly becomes an error type. Declaration diagnostics expose that, and they cost
	/// much less than a full set of diagnostics because the compiler doesn't bind any method bodies to find them.
	/// </remarks>
	/// <param name="problems">The list to add to.</param>
	/// <param name="cancellationToken">The token that cancels the check.</param>
	/// <returns>The task that completes when every project has been checked.</returns>
	private async Task AddCompileProblemsAsync(List<LoadProblem> problems, CancellationToken cancellationToken)
	{
		foreach (Project project in _solution.Projects)
		{
			Compilation? compilation = await project.GetCompilationAsync(cancellationToken);
			if (compilation is null)
			{
				continue;
			}

			Diagnostic[] errors = [.. compilation.GetDeclarationDiagnostics(cancellationToken)
				.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && !diagnostic.IsWarningAsError)];

			if (errors.Length > 0)
			{
				problems.Add(new LoadProblem(
					"CompileErrors",
					$"{this.GetIdentity(project)} has {errors.Length} compile error(s) in its declarations, so results "
						+ $"that involve it can be incomplete. The first is {errors[0].Id}: {errors[0].GetMessage()} "
						+ "If packages are missing, restore the solution and then reload it."));
			}
		}
	}
}
