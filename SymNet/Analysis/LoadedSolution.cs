using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.MSBuild;

namespace SymNet.Analysis;

/// <summary>
/// Represents a solution loaded from disk, along with the Roslyn workspace that owns it and the analyzers that it builds.
/// </summary>
/// <remarks>
/// <para>
/// The content is a snapshot. It never changes after loading, even when the files on disk do. Only
/// <see cref="Freshness"/> and <see cref="FileChanges"/> can, because they say whether the snapshot still matches the files.
/// </para>
/// <para>
/// Reading from several threads at once is safe, but checking the files or disposing the instance while a query is using it
/// isn't.
/// </para>
/// </remarks>
public sealed class LoadedSolution : IDisposable
{
	private const string TARGET_FRAMEWORK_OPTION = "build_property.TargetFramework";

	private readonly AnalyzerLoader? _analyzerLoader;
	private readonly string _directory;
	private readonly ConcurrentDictionary<SyntaxTree, (string Path, bool IsSourceGenerated)> _files = [];
	private readonly ConcurrentDictionary<ProjectId, ProjectIdentity> _identities = [];
	private readonly SnapshotFiles _snapshotFiles;
	private readonly Solution _solution;
	private readonly MSBuildWorkspace _workspace;
	private bool _disposed;
	private ImmutableArray<SearchedDocument> _documents;

	/// <summary>
	/// Gets or sets the references to members in brackets that Roslyn's search doesn't find.
	/// </summary>
	/// <remarks>
	/// Several searches can set this at once. The solution never changes, so they can only find the same references.
	/// </remarks>
	/// <value>The references, or an uninitialized array if no search has looked for them yet.</value>
	internal ImmutableArray<AdditionalReference> BracketReferences { get; set; }

	/// <summary>
	/// Gets or sets the crefs that are written as the documentation ID of something that the solution declares.
	/// </summary>
	/// <remarks>
	/// Several searches can set this at once. The solution never changes, so they can only find the same crefs.
	/// </remarks>
	/// <value>The crefs, or an uninitialized array if no search has looked for them yet.</value>
	internal ImmutableArray<IdCref> IdCrefs { get; set; }

	/// <summary>
	/// Gets the files that have changed since the solution was loaded, as far as the last check found out.
	/// </summary>
	/// <value>
	/// The changes, or <see langword="null"/> if <see cref="Freshness"/> is <see langword="null"/>. Each call creates a new
	/// instance.
	/// </value>
	public FileChanges? FileChanges => _snapshotFiles.GetChanges(this.GetRelativePath);

	/// <summary>
	/// Gets what the last check found out about whether the solution still matches the files on disk.
	/// </summary>
	/// <remarks>
	/// <para>
	/// This instance doesn't check the files on its own. A <see cref="SolutionHost"/> does that before it runs a query. This is
	/// independent of <see cref="Problems"/>, which are about loading the solution and not about what happened afterwards.
	/// </para>
	/// <para>
	/// Files that documentation includes are only read when a query needs them. One that was written after loading started makes
	/// the solution outdated at that moment, so a query has to read this after the documentation.
	/// </para>
	/// </remarks>
	/// <value>
	/// The reason that results can be outdated, or <see langword="null"/> if no change was detected, which doesn't mean that
	/// there is none.
	/// </value>
	public Freshness? Freshness => _snapshotFiles.Freshness;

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
	/// <remarks>
	/// An empty list doesn't mean that the solution compiles. Loading checks that the source files of every project could
	/// be read and that their declarations compile, but it only checks the method bodies of a project that Roslyn warned
	/// about.
	/// </remarks>
	/// <value>The problems detected while loading, or an empty list if there are none.</value>
	public IReadOnlyList<LoadProblem> Problems { get; }

	/// <summary>
	/// Gets the warnings that MSBuild and Roslyn gave while loading, which by themselves don't make results from this
	/// solution incomplete.
	/// </summary>
	/// <value>The warnings, without repetitions, or an empty list if there are none.</value>
	public IReadOnlyList<LoadWarning> Warnings { get; }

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
	/// Initializes a new <see cref="LoadedSolution"/> instance that takes ownership of a workspace and an analyzer loader.
	/// </summary>
	/// <param name="workspace">The workspace to dispose along with this instance.</param>
	/// <param name="analyzerLoader">
	/// The loader to dispose along with this instance, or <see langword="null"/> if the solution doesn't need one.
	/// </param>
	/// <param name="solution">The snapshot that the workspace loaded.</param>
	/// <param name="fullPath">The full path of the solution file.</param>
	/// <param name="loadedAt">The time that loading started.</param>
	/// <param name="problems">The problems found while loading.</param>
	/// <param name="warnings">The warnings that MSBuild and Roslyn gave while loading.</param>
	/// <param name="snapshotFiles">The state that the files had before Roslyn read them.</param>
	private LoadedSolution(
		MSBuildWorkspace workspace,
		AnalyzerLoader? analyzerLoader,
		Solution solution,
		string fullPath,
		DateTimeOffset loadedAt,
		IReadOnlyList<LoadProblem> problems,
		IReadOnlyList<LoadWarning> warnings,
		SnapshotFiles snapshotFiles)
	{
		_analyzerLoader = analyzerLoader;
		_snapshotFiles = snapshotFiles;
		_workspace = workspace;
		_solution = solution;
		_directory = Path.GetDirectoryName(fullPath)!;
		this.FullPath = fullPath;
		this.LoadedAt = loadedAt;
		this.Problems = problems;
		this.Warnings = warnings;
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
	public static Task<LoadedSolution> LoadAsync(string solutionPath, CancellationToken cancellationToken)
	{
		return LoadAsync(solutionPath, RoslynInternals.Default, cancellationToken);
	}

	/// <summary>
	/// Loads a solution from disk, with specific access to the internals of Roslyn.
	/// </summary>
	/// <remarks>
	/// Tests use this to load a solution as if Roslyn no longer had one of the internals. The solution still loads then, and
	/// <see cref="Problems"/> says what couldn't be checked.
	/// </remarks>
	/// <param name="solutionPath">The path of the solution file, absolute or relative to the current directory.</param>
	/// <param name="internals">The access to the internals of Roslyn.</param>
	/// <param name="cancellationToken">The token that cancels loading.</param>
	/// <returns>The loaded solution, which the caller must dispose.</returns>
	/// <exception cref="AnalysisException">
	/// Thrown when the solution file doesn't exist or can't be read as a solution.
	/// </exception>
	/// <exception cref="OperationCanceledException">Thrown when loading is canceled.</exception>
	internal static async Task<LoadedSolution> LoadAsync(
		string solutionPath,
		RoslynInternals internals,
		CancellationToken cancellationToken)
	{
		string fullPath = Path.GetFullPath(solutionPath);
		if (!File.Exists(fullPath))
		{
			throw new AnalysisException($"The solution file '{fullPath}' doesn't exist.");
		}

		DateTimeOffset loadedAt = DateTimeOffset.UtcNow;
		MSBuildWorkspace workspace = MSBuildWorkspace.Create();
		AnalyzerLoader? analyzerLoader = null;
		try
		{
			using MSBuildLog log = new();
			Solution opened = await workspace.OpenSolutionAsync(
				fullPath,
				log.Logger,
				cancellationToken: cancellationToken).ConfigureAwait(false);
			log.Read(cancellationToken);
			IncludedFiles includedFiles = new();
			(Solution solution, analyzerLoader) = AnalyzerLoader.Attach(
				includedFiles.Attach(RemoveMissingAnalyzers(opened)),
				Path.GetDirectoryName(fullPath)! + Path.DirectorySeparatorChar);
			ConcurrentDictionary<AnalyzerReference, string> analyzerErrors = CollectAnalyzerErrors(solution);

			// Opening a solution doesn't read any source or load any analyzer, and everything below does. Only in this order can a
			// file that changes in the meantime be recognized later.
			SnapshotFiles snapshotFiles = new(opened, solution, fullPath, log.ImportedFiles, loadedAt.UtcDateTime);
			includedFiles.TrackIn(snapshotFiles);

			// Roslyn calls every MSBuild warning a Failure, so the log has to tell those apart.
			List<LoadProblem> problems = [.. workspace.Diagnostics
				.Where(diagnostic => diagnostic.Kind == WorkspaceDiagnosticKind.Failure && !log.IsWarning(diagnostic))
				.Select(static diagnostic => new LoadProblem("Failure", diagnostic.Message))];
			List<LoadWarning> warnings = [];

			// Roslyn's own warnings look alike whether they are harmless, such as a file that is listed twice, or not, such
			// as a reference that it had to remove. Only compiling the project shows whether anything is missing.
			WorkspaceDiagnostic[] notices = [.. workspace.Diagnostics
				.Where(static diagnostic => diagnostic.Kind == WorkspaceDiagnosticKind.Warning)];
			HashSet<ProjectId> suspects = notices.All(static notice => notice is ProjectDiagnostic)
				? [.. notices.OfType<ProjectDiagnostic>().Select(static notice => notice.ProjectId)]
				: [.. solution.ProjectIds];

			LoadedSolution loaded = new(
				workspace,
				analyzerLoader,
				solution,
				fullPath,
				loadedAt,
				problems,
				warnings,
				snapshotFiles);
			loaded.AddMissingAnalyzerProblems(problems, opened);
			await loaded.AddMissingSourceProblemsAsync(problems, internals, cancellationToken).ConfigureAwait(false);

			// Every project is compiled at this point, so every source generator has run.
			loaded.AddFailedAnalyzerProblems(problems, analyzerErrors);
			Dictionary<ProjectId, Diagnostic[]> compileErrors = await FindCompileErrorsAsync(
				solution,
				suspects,
				cancellationToken).ConfigureAwait(false);
			await loaded.AddGeneratorProblemsAsync(problems, compileErrors, internals, cancellationToken).ConfigureAwait(false);
			loaded.AddCompileProblems(problems, suspects, compileErrors);

			// A project that targets several frameworks gives the same warning once for each.
			warnings.AddRange(log.Warnings
				.Select(warning => new LoadWarning(
					warning.Code,
					warning.ProjectFile is null ? null : loaded.GetRelativePath(warning.ProjectFile),
					warning.Message ?? string.Empty))
				.Concat(notices.Select(notice => new LoadWarning(
					Code: null,
					notice is ProjectDiagnostic { ProjectId: ProjectId id } && solution.GetProject(id)?.FilePath is string path
						? loaded.GetRelativePath(path)
						: null,
					notice.Message)))
				.Distinct());

			return loaded;
		}
		catch (Exception exception)
		{
			workspace.Dispose();
			analyzerLoader?.Dispose();

			if (exception is OperationCanceledException)
			{
				throw;
			}

			throw new AnalysisException($"The solution '{fullPath}' couldn't be loaded: {exception.Message}", exception);
		}
	}

	/// <summary>
	/// Releases the workspace, the analyzers that the solution builds, and everything that they hold in memory.
	/// </summary>
	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}

		_disposed = true;
		_workspace.Dispose();
		_analyzerLoader?.Dispose();
	}

	/// <summary>
	/// Gets the identity of a project in this solution.
	/// </summary>
	/// <param name="project">The Roslyn project.</param>
	/// <returns>The project's identity.</returns>
	public ProjectIdentity GetIdentity(Project project)
	{
		// The snapshot never changes, and every query needs the identities of most projects.
		return _identities.GetOrAdd(
			project.Id,
			static (_, source) => source.Loaded.CreateIdentity(source.Project),
			(Loaded: this, Project: project));
	}

	/// <summary>
	/// Converts a file path to the form used in results.
	/// </summary>
	/// <param name="path">The path to convert.</param>
	/// <returns>
	/// The path relative to the solution's folder, with forward slashes. A path that isn't absolute is only given forward
	/// slashes.
	/// </returns>
	public string GetRelativePath(string path)
	{
		string relativePath = Path.IsPathFullyQualified(path) ? Path.GetRelativePath(_directory, path) : path;

		return relativePath.Replace('\\', '/');
	}

	/// <summary>
	/// Checks whether the files that the solution was loaded from have changed, and updates <see cref="Freshness"/>.
	/// </summary>
	/// <remarks>
	/// This never changes the snapshot. Calls can't overlap with each other, or with a query.
	/// </remarks>
	/// <param name="findAll">
	/// <see langword="true"/> to find every change; otherwise, <see langword="false"/> to stop once the solution is known to be
	/// outdated.
	/// </param>
	/// <param name="cancellationToken">The token that cancels the check.</param>
	/// <returns>The task that completes when the check is done.</returns>
	/// <exception cref="OperationCanceledException">Thrown when the check is canceled.</exception>
	internal Task CheckFilesAsync(bool findAll, CancellationToken cancellationToken)
	{
		return _snapshotFiles.CheckAsync(findAll, cancellationToken);
	}

	/// <summary>
	/// Gets the C# documents of every project, including those that source generators created.
	/// </summary>
	/// <remarks>
	/// This is safe to call from several threads at once. Only the first call takes time.
	/// </remarks>
	/// <param name="cancellationToken">The token that cancels running the source generators.</param>
	/// <returns>The documents, with one entry for each project and target framework that contains a file.</returns>
	/// <exception cref="ObjectDisposedException">Thrown when this instance has been disposed.</exception>
	internal async ValueTask<ImmutableArray<SearchedDocument>> GetDocumentsAsync(CancellationToken cancellationToken)
	{
		Solution solution = this.Solution;
		if (_documents.IsDefault)
		{
			ImmutableArray<SearchedDocument>.Builder documents = ImmutableArray.CreateBuilder<SearchedDocument>();
			foreach (Project project in solution.Projects)
			{
				if (project.Language == LanguageNames.CSharp)
				{
					foreach (Document document in project.Documents)
					{
						documents.Add(new SearchedDocument(document));
					}

					foreach (Document document in await project.GetSourceGeneratedDocumentsAsync(cancellationToken).ConfigureAwait(false))
					{
						documents.Add(new SearchedDocument(document));
					}
				}
			}

			_ = ImmutableInterlocked.InterlockedInitialize(ref _documents, documents.ToImmutable());
		}

		return _documents;
	}

	/// <summary>
	/// Gets what results say about the file of a syntax tree in this solution.
	/// </summary>
	/// <remarks>
	/// This is safe to call from several threads at once. Later calls for the same tree return the same path instance.
	/// </remarks>
	/// <param name="tree">The syntax tree.</param>
	/// <returns>The path in the form used in results, and whether a source generator created the file.</returns>
	internal (string Path, bool IsSourceGenerated) GetFile(SyntaxTree tree)
	{
		// The path doesn't show whether the file exists. Roslyn puts source-generated files in the obj folder, where MSBuild
		// also writes real ones.
		return _files.GetOrAdd(
			tree,
			static (key, loaded) => (loaded.GetRelativePath(key.FilePath), loaded._solution.GetDocument(key) is SourceGeneratedDocument),
			this);
	}

	/// <summary>
	/// Starts to collect the reasons that analyzers can't be loaded.
	/// </summary>
	/// <remarks>
	/// Roslyn loads an analyzer when something first needs it, and only for a project that it can generate source for. One that
	/// can only report diagnostics is never loaded, so whether it could be makes no difference.
	/// </remarks>
	/// <param name="solution">The solution, before anything compiles it.</param>
	/// <returns>
	/// The reason for each analyzer that fails, which Roslyn adds to from any thread. Each project has analyzers of its own, even
	/// if they are from the same file.
	/// </returns>
	private static ConcurrentDictionary<AnalyzerReference, string> CollectAnalyzerErrors(Solution solution)
	{
		ConcurrentDictionary<AnalyzerReference, string> errors = new(ReferenceEqualityComparer.Instance);
		foreach (Project project in solution.Projects)
		{
			foreach (AnalyzerReference analyzer in project.AnalyzerReferences)
			{
				if (analyzer is AnalyzerFileReference file)
				{
					// Roslyn creates the source generators of an assembly in random order, so the first error isn't always the same.
					file.AnalyzerLoadFailed += (_, failure) => errors.AddOrUpdate(
						file,
						static (_, error) => error,
						static (_, known, error) => string.CompareOrdinal(known, error) <= 0 ? known : error,
						Describe(failure));
				}
			}
		}

		return errors;
	}

	/// <summary>
	/// Describes to a client why an analyzer couldn't be loaded.
	/// </summary>
	/// <param name="failure">What Roslyn says about it.</param>
	/// <returns>The sentence to end a message with.</returns>
	private static string Describe(AnalyzerLoadFailureEventArgs failure)
	{
		if (failure.ErrorCode == AnalyzerLoadFailureEventArgs.FailureErrorCode.ReferencesNewerCompiler)
		{
			return $"It was built for version {failure.ReferencedCompilerVersion} of the compiler, but SymNet uses version "
				+ $"{typeof(Compilation).Assembly.GetName().Version}.";
		}

		// The outer exceptions only say that loading the assembly or calling the constructor failed.
		string message = failure.Exception?.GetBaseException().Message ?? failure.Message;

		return failure.TypeName is null ? message : $"{failure.TypeName}: {message}";
	}

	/// <summary>
	/// Finds the error in an exception that means that an assembly couldn't be loaded.
	/// </summary>
	/// <remarks>
	/// The runtime puts the full name of the assembly in such an exception. Code that can't open some other file throws the same
	/// types of exception, but with a path in them.
	/// </remarks>
	/// <param name="exception">The exception that a source generator threw.</param>
	/// <returns>
	/// The exception itself or one inside it, or <see langword="null"/> if something else is the reason.
	/// </returns>
	private static Exception? FindAssemblyLoadError(Exception exception)
	{
		for (Exception? current = exception; current is not null; current = current.InnerException)
		{
			string? name = current switch
			{
				BadImageFormatException error => error.FileName,
				FileLoadException error => error.FileName,
				FileNotFoundException error => error.FileName,
				_ => null,
			};
			if (name is not null
				&& name.Contains(", Version=", StringComparison.Ordinal)
				&& name.Contains(", PublicKeyToken=", StringComparison.Ordinal))
			{
				return current;
			}
		}

		return null;
	}

	/// <summary>
	/// Finds the compile errors of each project.
	/// </summary>
	/// <remarks>
	/// Roslyn doesn't report a missing NuGet package as a load problem. The project loads without the reference, and
	/// each type that depends on it quietly becomes an error type. Declaration diagnostics expose that, and they cost
	/// much less than a full set of diagnostics because the compiler doesn't bind any method bodies to find them. Only
	/// the suspects get the full set, so an error that is in a method body of another project isn't found.
	/// </remarks>
	/// <param name="solution">The solution.</param>
	/// <param name="suspects">The projects to check completely, because something was unusual about loading them.</param>
	/// <param name="cancellationToken">The token that cancels the check.</param>
	/// <returns>The errors of each project that has any.</returns>
	private static async Task<Dictionary<ProjectId, Diagnostic[]>> FindCompileErrorsAsync(
		Solution solution,
		HashSet<ProjectId> suspects,
		CancellationToken cancellationToken)
	{
		Dictionary<ProjectId, Diagnostic[]> result = [];
		foreach (Project project in solution.Projects)
		{
			Compilation? compilation = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
			if (compilation is null)
			{
				continue;
			}

			Diagnostic[] errors = [.. (suspects.Contains(project.Id)
				? compilation.GetDiagnostics(cancellationToken)
				: compilation.GetDeclarationDiagnostics(cancellationToken))
				.Where(IsError)];

			if (errors.Length > 0)
			{
				result.Add(project.Id, errors);
			}
		}

		return result;
	}

	/// <summary>
	/// Determines whether a diagnostic is an error, and not a warning that the project treats as one.
	/// </summary>
	/// <param name="diagnostic">The diagnostic, with the severity that the project gives it.</param>
	/// <returns><see langword="true"/> if it is an error; otherwise, <see langword="false"/>.</returns>
	private static bool IsError(Diagnostic diagnostic)
	{
		return diagnostic.Severity == DiagnosticSeverity.Error && !diagnostic.IsWarningAsError;
	}

	/// <summary>
	/// Removes the analyzers that don't exist from every project of a solution.
	/// </summary>
	/// <remarks>
	/// Roslyn only keeps them to report them. When a search looks for derived types in a project that has one, Roslyn throws
	/// an exception. An analyzer that doesn't exist can't generate any source, so nothing else changes without it.
	/// </remarks>
	/// <param name="solution">The solution, as Roslyn loaded it.</param>
	/// <returns>The solution without them, which is the same instance if every analyzer exists.</returns>
	private static Solution RemoveMissingAnalyzers(Solution solution)
	{
		Solution result = solution;
		foreach (Project project in solution.Projects)
		{
			foreach (AnalyzerReference analyzer in project.AnalyzerReferences)
			{
				if (analyzer is UnresolvedAnalyzerReference)
				{
					result = result.RemoveAnalyzerReference(project.Id, analyzer);
				}
			}
		}

		return result;
	}

	/// <summary>
	/// Adds a problem for each project that has compile errors.
	/// </summary>
	/// <param name="problems">The list to add to.</param>
	/// <param name="suspects">The projects that were checked completely, and not only their declarations.</param>
	/// <param name="compileErrors">The errors that <see cref="FindCompileErrorsAsync"/> found.</param>
	private void AddCompileProblems(
		List<LoadProblem> problems,
		HashSet<ProjectId> suspects,
		Dictionary<ProjectId, Diagnostic[]> compileErrors)
	{
		foreach (Project project in _solution.Projects)
		{
			if (compileErrors.TryGetValue(project.Id, out Diagnostic[]? errors))
			{
				string scope = suspects.Contains(project.Id) ? "" : " in its declarations";
				problems.Add(new LoadProblem(
					"CompileErrors",
					$"{this.GetIdentity(project)} has {errors.Length} compile error(s){scope}, "
						+ $"so results that involve it can be incomplete. The first is {errors[0].Id}: {errors[0].GetMessage()} "
						+ "If packages are missing, restore the solution and then reload it."));
			}
		}
	}

	/// <summary>
	/// Adds a problem for each project that uses analyzers that couldn't be loaded.
	/// </summary>
	/// <param name="problems">The list to add to.</param>
	/// <param name="errors">The errors that <see cref="CollectAnalyzerErrors"/> collected.</param>
	private void AddFailedAnalyzerProblems(List<LoadProblem> problems, ConcurrentDictionary<AnalyzerReference, string> errors)
	{
		if (errors.IsEmpty)
		{
			return;
		}

		foreach (Project project in _solution.Projects)
		{
			int count = 0;
			string? first = null;
			foreach (AnalyzerReference analyzer in project.AnalyzerReferences)
			{
				if (errors.TryGetValue(analyzer, out string? error))
				{
					count++;
					first ??= $"'{this.GetRelativePath(analyzer.FullPath!)}': {error}";
				}
			}

			if (count > 0)
			{
				problems.Add(new LoadProblem(
					"FailedAnalyzer",
					$"{this.GetIdentity(project)} uses {count} analyzer(s) that couldn't be loaded, so the source that they should "
						+ "generate is missing from results. If a project of the solution contains them, build the solution and then "
						+ $"reload it. The first is {first}"));
			}
		}
	}

	/// <summary>
	/// Adds the problems of one project whose source generators didn't all finish.
	/// </summary>
	/// <param name="problems">The list to add to.</param>
	/// <param name="project">The project.</param>
	/// <param name="run">What its source generators did.</param>
	private void AddFailedGeneratorProblems(List<LoadProblem> problems, Project project, GeneratorDriverRunResult run)
	{
		int incomplete = 0;
		int failed = 0;
		string? firstIncomplete = null;
		string? firstFailed = null;
		foreach (GeneratorRunResult result in run.Results)
		{
			if (result.Exception is not Exception exception)
			{
				continue;
			}

			string generator = result.Generator.GetGeneratorType().ToString();
			if (FindAssemblyLoadError(exception) is Exception loadError)
			{
				incomplete++;
				firstIncomplete ??= $"{generator}: {loadError.Message}";
			}
			else
			{
				// These only say that there is another exception.
				while (exception is TypeInitializationException or TargetInvocationException && exception.InnerException is Exception inner)
				{
					exception = inner;
				}

				failed++;
				firstFailed ??= $"{generator}: {exception.GetType()}: {exception.Message}";
			}
		}

		if (incomplete > 0)
		{
			problems.Add(new LoadProblem(
				"FailedAnalyzer",
				$"{this.GetIdentity(project)} has {incomplete} source generator(s) that need an assembly that couldn't be loaded, so the "
					+ "source that they should generate is missing from results. A project has to list such an assembly as an analyzer "
					+ "too. If a project of the solution contains it, build the solution and then reload it. The first is "
					+ firstIncomplete));
		}

		if (failed > 0)
		{
			problems.Add(new LoadProblem(
				"FailedGenerator",
				$"{this.GetIdentity(project)} has {failed} source generator(s) that threw an exception, so the source that they should "
					+ "generate is missing from results. If a project of the solution contains them, fix them, build the solution, and "
					+ $"then reload it. The first is {firstFailed}"));
		}
	}

	/// <summary>
	/// Adds a problem if source generators of a project finished but reported errors.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Roslyn doesn't add these to the diagnostics of the compilation, so the check for compile errors can't find them. A source
	/// generator can still pass on an error that the compiler found, in which case this leaves it out. Such an error has the same
	/// ID and place, but isn't always the same instance, because many source generators only keep plain data.
	/// </para>
	/// <para>
	/// Roslyn has already applied what the project says about severities. Nobody but the source generator knows whether an error
	/// kept it from generating anything.
	/// </para>
	/// <para>
	/// A source generator can report the same error for every type, so the problem only has their number and the first one.
	/// </para>
	/// </remarks>
	/// <param name="problems">The list to add to.</param>
	/// <param name="project">The project.</param>
	/// <param name="run">What its source generators did.</param>
	/// <param name="compileErrors">The errors that are reported as compile errors of the project.</param>
	private void AddGeneratorErrorProblem(
		List<LoadProblem> problems,
		Project project,
		GeneratorDriverRunResult run,
		Diagnostic[] compileErrors)
	{
		HashSet<(string Id, FileLinePositionSpan Span)>? known = null;
		int generators = 0;
		int errors = 0;
		string? first = null;
		foreach (GeneratorRunResult result in run.Results)
		{
			// If it threw an exception, the only diagnostic is the one that Roslyn made from that.
			if (result.Exception is not null || result.Diagnostics.IsDefaultOrEmpty)
			{
				continue;
			}

			int before = errors;
			foreach (Diagnostic diagnostic in result.Diagnostics)
			{
				if (!IsError(diagnostic) || diagnostic.IsSuppressed)
				{
					continue;
				}

				if (compileErrors.Length > 0)
				{
					known ??= [.. compileErrors.Select(static error => (error.Id, error.Location.GetLineSpan()))];
					if (known.Contains((diagnostic.Id, diagnostic.Location.GetLineSpan())))
					{
						continue;
					}
				}

				errors++;
				first ??= $"{result.Generator.GetGeneratorType()}: {this.Describe(diagnostic)}";
			}

			if (errors > before)
			{
				generators++;
			}
		}

		if (errors > 0)
		{
			problems.Add(new LoadProblem(
				"GeneratorError",
				$"{this.GetIdentity(project)} has {generators} source generator(s) that reported {errors} error(s). Some of the source "
					+ "that they should generate can be missing from results, but doesn't have to be. A build lists every error. Fix "
					+ "them, build the solution if that changed a source generator in it, and then reload it. The first is "
					+ first));
		}
	}

	/// <summary>
	/// Adds the problems of each project with source generators that were loaded but didn't finish, or that reported errors.
	/// </summary>
	/// <remarks>
	/// <para>
	/// An assembly that a source generator depends on is only loaded when its code needs it, so the lack of one also shows up
	/// here. That is a different problem from an error in the source generator itself, because building the solution can be enough
	/// to solve it.
	/// </para>
	/// <para>
	/// The problems only contain text. Anything else from the result would keep the assemblies of the source generators in
	/// memory for as long as someone keeps the problems.
	/// </para>
	/// <para>
	/// The result comes from a part of Roslyn that isn't public. If a version of Roslyn doesn't have it, this method adds a
	/// problem that says so instead, and the solution stays usable.
	/// </para>
	/// </remarks>
	/// <param name="problems">The list to add to.</param>
	/// <param name="compileErrors">The errors that <see cref="FindCompileErrorsAsync"/> found.</param>
	/// <param name="internals">The access to the internals of Roslyn.</param>
	/// <param name="cancellationToken">The token that cancels the check.</param>
	/// <returns>The task that completes when every project has been checked.</returns>
	private async Task AddGeneratorProblemsAsync(
		List<LoadProblem> problems,
		Dictionary<ProjectId, Diagnostic[]> compileErrors,
		RoslynInternals internals,
		CancellationToken cancellationToken)
	{
		try
		{
			foreach (Project project in _solution.Projects)
			{
				if (await internals.GetGeneratorRunAsync(project, cancellationToken).ConfigureAwait(false) is GeneratorDriverRunResult run)
				{
					this.AddFailedGeneratorProblems(problems, project, run);
					this.AddGeneratorErrorProblem(problems, project, run, compileErrors.GetValueOrDefault(project.Id, []));
				}
			}
		}
		catch (RoslynIncompatibleException exception)
		{
			problems.Add(new LoadProblem(
				"UnverifiedGenerator",
				"SymNet can't check whether every source generator finished, or whether any reported an error. The solution can still be "
					+ "analyzed, but if one did either, nothing else reports that the source that it should generate can be missing from "
					+ $"results. Reloading doesn't bring the check back, only a new version of SymNet can. {exception.Message}"));
		}
	}

	/// <summary>
	/// Adds a problem for each project that uses analyzers that don't exist.
	/// </summary>
	/// <remarks>
	/// Source generators are analyzers too, and Roslyn can't tell which of the missing ones would generate source. The usual
	/// reason is a project of the solution that contains the analyzer and isn't built yet.
	/// </remarks>
	/// <param name="problems">The list to add to.</param>
	/// <param name="opened">The solution as Roslyn loaded it, which still has the missing analyzers.</param>
	private void AddMissingAnalyzerProblems(List<LoadProblem> problems, Solution opened)
	{
		foreach (Project project in opened.Projects)
		{
			int count = 0;
			string? first = null;
			foreach (AnalyzerReference analyzer in project.AnalyzerReferences)
			{
				if (analyzer is UnresolvedAnalyzerReference { FullPath: string path })
				{
					// The project can list a path that is relative to its own folder.
					count++;
					first ??= this.GetRelativePath(Path.Combine(Path.GetDirectoryName(project.FilePath) ?? "", path));
				}
			}

			if (count > 0)
			{
				problems.Add(new LoadProblem(
					"MissingAnalyzer",
					$"{this.GetIdentity(project)} uses {count} analyzer(s) that don't exist. If any of them is a source generator, the "
						+ "source that it should generate is missing from results. If a project of the solution contains them, build "
						+ $"the solution and then reload it. The first is '{first}'."));
			}
		}
	}

	/// <summary>
	/// Adds a problem for each project that lists source files that Roslyn couldn't read.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The compiler refuses to build such a project, but Roslyn treats each of the files as an empty one and doesn't report
	/// anything. That is why only the documents with an empty syntax tree are checked. Most projects have none, so this
	/// costs almost nothing once the project is compiled.
	/// </para>
	/// <para>
	/// The errors are those from when Roslyn read the files, so it makes no difference what happened to a file since then.
	/// Files that the build generates aren't a false alarm, because loading a solution generates them too.
	/// </para>
	/// <para>
	/// The errors come from a part of Roslyn that isn't public. If a version of Roslyn doesn't have it, this method adds a
	/// problem that says so instead, whether or not any document is empty, and the solution stays usable.
	/// </para>
	/// </remarks>
	/// <param name="problems">The list to add to.</param>
	/// <param name="internals">The access to the internals of Roslyn.</param>
	/// <param name="cancellationToken">The token that cancels the check.</param>
	/// <returns>The task that completes when every project has been checked.</returns>
	private async Task AddMissingSourceProblemsAsync(
		List<LoadProblem> problems,
		RoslynInternals internals,
		CancellationToken cancellationToken)
	{
		List<Document> empty = [];
		foreach (Project project in _solution.Projects)
		{
			// Compiling makes Roslyn read the files.
			Compilation? compilation = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
			empty.AddRange((compilation?.SyntaxTrees ?? [])
				.Where(static tree => tree.Length == 0)
				.Select(project.GetDocument)
				.OfType<Document>()
				.Where(static document => document is not SourceGeneratedDocument));
		}

		try
		{
			// Asking about any document shows whether Roslyn supports this, even when there is no empty one to ask about.
			if (_solution.Projects.SelectMany(static project => project.Documents).FirstOrDefault() is Document any)
			{
				_ = await internals.GetReadErrorAsync(any, cancellationToken).ConfigureAwait(false);
			}

			foreach (IGrouping<Project, Document> group in empty.GroupBy(static document => document.Project))
			{
				int count = 0;
				string? first = null;
				foreach (Document document in group)
				{
					if (await internals.GetReadErrorAsync(document, cancellationToken).ConfigureAwait(false) is string error)
					{
						count++;
						first ??= $"'{this.GetRelativePath(document.FilePath ?? document.Name)}': {error}";
					}
				}

				if (count > 0)
				{
					problems.Add(new LoadProblem(
						"MissingSource",
						$"{this.GetIdentity(group.Key)} lists {count} source file(s) that couldn't be read, so whatever they should "
							+ "declare or use is missing from results. If a build creates them, build the solution. Reload the "
							+ $"solution once they can be read. The first is {first}"));
				}
			}
		}
		catch (RoslynIncompatibleException exception)
		{
			string[] paths = [.. empty
				.Select(document => this.GetRelativePath(document.FilePath ?? document.Name))
				.Distinct()];
			string affected = paths.Length == 0
				? "No source file looks empty, so this load probably isn't affected."
				: $"{paths.Length} source file(s) look empty, but could be missing or unreadable instead. The first is '{paths[0]}'.";

			problems.Add(new LoadProblem(
				"UnverifiedSource",
				"SymNet can't check whether every source file was read. The solution can still be analyzed, but a file that couldn't "
					+ "be read looks empty, and nothing else reports that whatever it should declare or use is missing from results. "
					+ $"{affected} Reloading doesn't bring the check back, only a new version of SymNet can. {exception.Message}"));
		}
	}

	/// <summary>
	/// Creates the identity of a project in this solution.
	/// </summary>
	/// <param name="project">The Roslyn project.</param>
	/// <returns>The project's identity.</returns>
	private ProjectIdentity CreateIdentity(Project project)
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
	/// Describes to a client what a source generator reported.
	/// </summary>
	/// <param name="diagnostic">The diagnostic.</param>
	/// <returns>The ID, the file and line if there are any, and the message.</returns>
	private string Describe(Diagnostic diagnostic)
	{
		FileLinePositionSpan span = diagnostic.Location.GetLineSpan();
		string place = string.IsNullOrEmpty(span.Path)
			? ""
			: $" in '{this.GetRelativePath(span.Path)}' (line {span.StartLinePosition.Line + 1})";

		return $"{diagnostic.Id}{place}: {diagnostic.GetMessage()}";
	}
}
