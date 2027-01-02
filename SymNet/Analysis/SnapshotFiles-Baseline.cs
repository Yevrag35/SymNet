using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace SymNet.Analysis;

internal sealed partial class SnapshotFiles
{
	private const string ASSETS_FILE = "project.assets.json";
	private const string THIS_FILE_FOLDER = "$(MSBuildThisFileDirectory)";

	// MSBuild and the SDK look for these in the folder of a project and in every folder above it, and use the first.
	private static readonly string[] s_sharedFiles =
		["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "global.json"];
	private static readonly XmlReaderSettings s_projectFile = new() { DtdProcessing = DtdProcessing.Ignore };

	private readonly DateTime _loadStartedAt;
	private readonly Dictionary<string, TrackedFile> _trackedFiles = new(PathComparer);

	/// <summary>
	/// Initializes a new <see cref="SnapshotFiles"/> instance with the current state of the files of a solution.
	/// </summary>
	/// <remarks>
	/// Create it before anything makes Roslyn read the source. A file that changes after this then has different metadata, and
	/// comparing its content shows whether Roslyn read it before or after the change.
	/// </remarks>
	/// <param name="opened">The solution as Roslyn opened it, which still has the analyzers that don't exist.</param>
	/// <param name="solution">The solution that queries use, whose documents the files are compared with.</param>
	/// <param name="solutionPath">The full path of the solution file.</param>
	/// <param name="importedFiles">The full paths of the files that MSBuild is known to have imported.</param>
	/// <param name="loadStartedAt">The time in UTC that loading started, before MSBuild read any file.</param>
	public SnapshotFiles(
		Solution opened,
		Solution solution,
		string solutionPath,
		IReadOnlyCollection<string> importedFiles,
		DateTime loadStartedAt)
	{
		_loadStartedAt = loadStartedAt;
		string solutionFolder = Path.GetDirectoryName(solutionPath)! + Path.DirectorySeparatorChar;
		HashSet<string> projectFolders = new(PathComparer);
		HashSet<string> builtAssemblies = new(PathComparer);
		HashSet<string> sourceFolders = new(PathComparer);
		foreach (Project project in solution.Projects)
		{
			if (Path.GetDirectoryName(project.FilePath) is string folder)
			{
				_ = projectFolders.Add(folder);
			}

			if (project.OutputFilePath is string assembly)
			{
				_ = builtAssemblies.Add(assembly);
			}
		}

		this.AddOutputFolders(solution, projectFolders);
		this.TrackBuildFile(solutionPath, isKnownInput: true);
		foreach (Project project in solution.Projects)
		{
			this.TrackDocuments(project, sourceFolders);
			if (project.FilePath is string projectPath)
			{
				this.TrackBuildFile(projectPath, isKnownInput: true);
				this.TrackInput(FindAssetsFile(project, projectPath), isKnownInput: true, includeContent: true);
			}

			// Only files that a build of the solution or its author can replace matter. Those of packages and SDKs never change.
			foreach (MetadataReference reference in project.MetadataReferences)
			{
				if (reference is PortableExecutableReference { FilePath: string path } && IsInside(path, solutionFolder))
				{
					// There can be many, and they can be large, so a write counts as a change without comparing the content.
					_ = this.TrackInput(path, isKnownInput: true, includeContent: false);

					// Roslyn only reads the documentation of an assembly when something first asks for it, which can be long after this.
					_ = this.TrackInput(Path.ChangeExtension(path, ".xml"), isKnownInput: true, includeContent: false);
				}
			}
		}

		foreach (Project project in opened.Projects)
		{
			foreach (AnalyzerReference analyzer in project.AnalyzerReferences)
			{
				// A missing analyzer can have a path that is relative to the folder of its project.
				if (analyzer.FullPath is string listed)
				{
					string path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project.FilePath) ?? "", listed));
					if (IsInside(path, solutionFolder) || builtAssemblies.Contains(path))
					{
						this.TrackInput(path, isKnownInput: true, includeContent: true);
					}
				}
			}
		}

		foreach (string path in importedFiles)
		{
			this.TrackBuildFile(Path.GetFullPath(path), isKnownInput: true);
		}

		foreach (string folder in projectFolders)
		{
			foreach (string name in s_sharedFiles)
			{
				this.TrackSharedFile(folder, name);
			}

			this.TrackFolder(folder, isRecursive: true);
		}

		this.FindNewSources(loadStartedAt);

		// What is left are the folders of linked files. A project can include everything in one with a pattern, but searching the
		// folders inside it too would cover the whole repository if a single file at its root is linked.
		foreach (string folder in sourceFolders)
		{
			this.TrackFolder(folder, isRecursive: false);
		}

		this.FindNewSources(loadStartedAt);
		this.UpdateFreshness();

		// Only adding files needs to find them by their paths.
		_files = [.. _trackedFiles.Values];
		_trackedFiles.Clear();
		_trackedFiles.TrimExcess();
		_readMetadata = this.ReadMetadata;
	}

	/// <summary>
	/// Determines whether a path is inside a folder.
	/// </summary>
	/// <param name="path">The full path.</param>
	/// <param name="folder">The full path of the folder, which ends with a separator.</param>
	/// <returns><see langword="true"/> if it is; otherwise, <see langword="false"/>.</returns>
	public static bool IsInside(string path, string folder)
	{
		return path.StartsWith(
			folder,
			OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>
	/// Finds the folders that builds write to.
	/// </summary>
	/// <param name="solution">The solution.</param>
	/// <param name="projectFolders">The folders of its projects.</param>
	private void AddOutputFolders(Solution solution, HashSet<string> projectFolders)
	{
		foreach (string folder in projectFolders)
		{
			_ = _outputFolders.Add(Path.Combine(folder, "bin"));
			_ = _outputFolders.Add(Path.Combine(folder, "obj"));
		}

		foreach (Project project in solution.Projects)
		{
			AddOther(Path.GetDirectoryName(project.CompilationOutputInfo.AssemblyPath));
			AddOther(project.CompilationOutputInfo.GeneratedFilesOutputDirectory);
		}

		// A project can write next to its own source, and that folder still has to be searched for new files.
		void AddOther(string? folder)
		{
			if (string.IsNullOrEmpty(folder))
			{
				return;
			}

			folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
			foreach (string projectFolder in projectFolders)
			{
				if (IsInside(projectFolder + Path.DirectorySeparatorChar, folder + Path.DirectorySeparatorChar))
				{
					return;
				}
			}

			_ = _outputFolders.Add(folder);
		}
	}

	/// <summary>
	/// Determines whether a path is in one of the folders that builds write to.
	/// </summary>
	/// <param name="path">The full path.</param>
	/// <returns><see langword="true"/> if it is; otherwise, <see langword="false"/>.</returns>
	private bool IsOutput(string path)
	{
		for (string? folder = Path.GetDirectoryName(path); folder is not null; folder = Path.GetDirectoryName(folder))
		{
			if (_outputFolders.Contains(folder))
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Determines whether a file was written after loading the solution started.
	/// </summary>
	/// <param name="lastWriteTime">The time of the last write in UTC, if it is known.</param>
	/// <returns>
	/// <see langword="true"/> if it was; otherwise, <see langword="false"/>, which includes a time in the future, because that
	/// says nothing about when the file was written.
	/// </returns>
	private bool IsWrittenSinceLoadStarted(DateTime? lastWriteTime)
	{
		return lastWriteTime >= _loadStartedAt && lastWriteTime <= DateTime.UtcNow;
	}

	/// <summary>
	/// Starts to track a file that MSBuild reads, and the files that it imports.
	/// </summary>
	/// <param name="path">The full path of the file.</param>
	/// <param name="isKnownInput">Whether MSBuild is known to read the file for this solution.</param>
	private void TrackBuildFile(string path, bool isKnownInput)
	{
		if (!this.TrackInput(path, isKnownInput, includeContent: true))
		{
			return;
		}

		// The log of MSBuild only has the imports of projects that other projects refer to. This finds those of the others, as
		// long as the path doesn't need properties that only MSBuild can evaluate.
		List<(string Path, bool IsConditional)> imports = [];
		try
		{
			using XmlReader reader = XmlReader.Create(path, s_projectFile);
			while (reader.ReadToFollowing("Import"))
			{
				string? import = reader.GetAttribute("Project")?
					.Replace(THIS_FILE_FOLDER, Path.GetDirectoryName(path) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
					.Replace('\\', Path.DirectorySeparatorChar);
				if (!string.IsNullOrWhiteSpace(import) && reader.GetAttribute("Sdk") is null && import.AsSpan().IndexOfAny("$%@*?") < 0)
				{
					imports.Add((Path.GetFullPath(import, Path.GetDirectoryName(path)!), reader.GetAttribute("Condition") is not null));
				}
			}
		}
		catch (Exception exception) when (exception is XmlException || TrackedFile.IsReadError(exception))
		{
			// Solution files of the older format aren't XML. MSBuild reports any other file that it can't read.
		}

		foreach ((string import, bool isConditional) in imports)
		{
			if (File.Exists(import))
			{
				this.TrackBuildFile(import, isKnownInput && !isConditional);
			}
		}
	}

	/// <summary>
	/// Starts to track the documents of a project.
	/// </summary>
	/// <param name="project">The project.</param>
	/// <param name="sourceFolders">The set to add the folders of source files to, except for those that builds write to.</param>
	private void TrackDocuments(Project project, HashSet<string> sourceFolders)
	{
		foreach (Document document in project.Documents)
		{
			if (document.FilePath is string path)
			{
				path = Path.GetFullPath(path);
				_ = _knownPaths.Add(path);
				if (!this.IsOutput(path))
				{
					_ = sourceFolders.Add(Path.GetDirectoryName(path)!);
				}
				else if (path.EndsWith(".AssemblyInfo.cs", StringComparison.OrdinalIgnoreCase))
				{
					// The SDK writes the current Git commit to this file, so it changes with the first build after every commit.
					// Everything else in it comes from files that are tracked.
					continue;
				}

				this.TrackDocument(path, document);
			}
		}

		foreach (TextDocument document in project.AdditionalDocuments)
		{
			if (document.FilePath is string path)
			{
				this.TrackDocument(Path.GetFullPath(path), document);
			}
		}

		foreach (TextDocument document in project.AnalyzerConfigDocuments)
		{
			if (document.FilePath is string path)
			{
				this.TrackDocument(Path.GetFullPath(path), document);
			}
		}
	}

	/// <summary>
	/// Starts to track a file that Roslyn reads.
	/// </summary>
	/// <param name="path">The full path of the file.</param>
	/// <param name="document">The document.</param>
	private void TrackDocument(string path, TextDocument document)
	{
		ref TrackedFile? file = ref CollectionsMarshal.GetValueRefOrAddDefault(_trackedFiles, path, out bool isTracked);
		if (!isTracked)
		{
			file = new TrackedFile(path) { IsKnownInput = true };
			_ = file.Capture(includeContent: false);
		}

		file!.AddDocument(document);
	}

	/// <summary>
	/// Starts to track a folder whose new source files can belong to a project.
	/// </summary>
	/// <param name="folder">The full path of the folder.</param>
	/// <param name="isRecursive">Whether new source files in the folders inside it matter too.</param>
	private void TrackFolder(string folder, bool isRecursive)
	{
		if (_knownPaths.Add(folder))
		{
			_folders.Add(new TrackedFolder(folder, isRecursive));
		}
	}

	/// <summary>
	/// Starts to track a file that isn't a document.
	/// </summary>
	/// <remarks>
	/// MSBuild read the file before this, so if it was written while the solution was loading, there is no way to know which
	/// version MSBuild saw. That is reported as a possible change.
	/// </remarks>
	/// <param name="path">The full path of the file.</param>
	/// <param name="isKnownInput">Whether the solution is known to depend on the file.</param>
	/// <param name="includeContent">Whether to compare the content before reporting that the file was modified.</param>
	/// <returns>
	/// <see langword="true"/> if the file wasn't tracked before; otherwise, <see langword="false"/>.
	/// </returns>
	private bool TrackInput(string path, bool isKnownInput, bool includeContent)
	{
		ref TrackedFile? file = ref CollectionsMarshal.GetValueRefOrAddDefault(_trackedFiles, path, out bool isTracked);
		if (isTracked)
		{
			file!.IsKnownInput |= isKnownInput;

			return false;
		}

		file = new TrackedFile(path) { IsKnownInput = isKnownInput };
		if (this.IsWrittenSinceLoadStarted(file.Capture(includeContent)))
		{
			this.Report(path, FileChangeKind.Modified, isPossible: true);
		}

		return true;
	}

	/// <summary>
	/// Starts to track the files with a name that MSBuild or the SDK looks for in a folder and in those above it.
	/// </summary>
	/// <remarks>
	/// That includes the places where the file doesn't exist, but would be used if it did.
	/// </remarks>
	/// <param name="folder">The full path of the folder of a project.</param>
	/// <param name="name">The name of the file.</param>
	private void TrackSharedFile(string folder, string name)
	{
		bool isFound = false;
		for (string? current = folder; current is not null; current = Path.GetDirectoryName(current))
		{
			string path = Path.Combine(current, name);
			if (File.Exists(path))
			{
				// Only the first one is used, unless it imports the next one itself.
				this.TrackBuildFile(path, isKnownInput: !isFound);
				isFound = true;
			}
			else if (!isFound)
			{
				_ = this.TrackInput(path, isKnownInput: false, includeContent: false);
			}
		}
	}

	/// <summary>
	/// Finds the file that says which packages a project was restored with.
	/// </summary>
	/// <param name="project">The project.</param>
	/// <param name="projectPath">The full path of the project file.</param>
	/// <returns>The full path of the file, which doesn't exist if the project isn't restored.</returns>
	private static string FindAssetsFile(Project project, string projectPath)
	{
		for (string? folder = Path.GetDirectoryName(project.CompilationOutputInfo.AssemblyPath);
			folder is not null;
			folder = Path.GetDirectoryName(folder))
		{
			string path = Path.Combine(folder, ASSETS_FILE);
			if (File.Exists(path))
			{
				return path;
			}
		}

		return Path.Combine(Path.GetDirectoryName(projectPath)!, "obj", ASSETS_FILE);
	}
}
