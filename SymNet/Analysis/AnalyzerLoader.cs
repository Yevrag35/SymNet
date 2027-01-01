using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace SymNet.Analysis;

/// <summary>
/// Represents the analyzers and source generators of one loaded solution that a build can replace.
/// </summary>
/// <remarks>
/// <para>
/// Roslyn loads each analyzer once, for as long as the process runs, and keeps its file open. That suits those of NuGet
/// packages and of .NET, which never change, so they stay with Roslyn. An instance loads the others from the content that
/// their files have now, and a later instance does that again. If an analyzer from a package needs an assembly that only the
/// solution builds, Roslyn loads that assembly too, and a later instance doesn't replace it.
/// </para>
/// <para>
/// The files are only open while they are read, and nothing is copied to another place. An assembly that is loaded this way
/// has no location, so a source generator can't use its own to find other files. The same is true for the compiler on Linux
/// and macOS, and the one on Windows gives it the location of a copy. Libraries that aren't .NET assemblies are the
/// exception: Windows can only load them from their file, and keeps it open for as long as the process runs.
/// </para>
/// <para>
/// Dispose the instance along with the solution. The runtime unloads the assemblies once nothing uses them anymore. It can't
/// do that if a source generator leaves something behind that lives as long as the process, such as a handler of a static
/// event or a thread that doesn't end.
/// </para>
/// <para>
/// Loading assemblies is safe from several threads at once. Disposing the instance isn't, while anything uses the solution.
/// </para>
/// </remarks>
internal sealed class AnalyzerLoader : IAnalyzerAssemblyLoader, IDisposable
{
	private const string NUGET_PACKAGE_FILE = ".nupkg.metadata";

	private static readonly string s_dotnetFile = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";

	// Two folders can have different versions of the same assembly, so each of them needs a context of its own.
	private readonly Dictionary<string, AssemblyLoadContext> _contexts = new(SnapshotFiles.PathComparer);
	private readonly Lock _lock = new();

	// The paths of everything that is listed as an analyzer, by the name of the file without its extension.
	private readonly Dictionary<string, SortedSet<string>> _paths = new(StringComparer.OrdinalIgnoreCase);
	private bool _disposed;

	/// <summary>
	/// Initializes a new <see cref="AnalyzerLoader"/> instance that doesn't know any analyzers yet.
	/// </summary>
	private AnalyzerLoader()
	{
	}

	/// <summary>
	/// Makes the projects of a solution load the analyzers that a build can replace through a new instance.
	/// </summary>
	/// <remarks>
	/// Call this before anything needs a compilation, because that is when Roslyn loads source generators. The analyzers keep
	/// their paths and their order.
	/// </remarks>
	/// <param name="solution">The solution, as Roslyn loaded it.</param>
	/// <param name="solutionFolder">The full path of the solution's folder, which ends with a separator.</param>
	/// <returns>
	/// The solution to use, and the instance to dispose along with it. If no analyzer can be replaced, the solution is the
	/// same one, and there is no instance.
	/// </returns>
	public static (Solution Solution, AnalyzerLoader? Loader) Attach(Solution solution, string solutionFolder)
	{
		AnalyzerLoader? loader = null;
		Solution result = solution;
		Dictionary<string, bool> installedFolders = new(SnapshotFiles.PathComparer);
		foreach (Project project in solution.Projects)
		{
			IReadOnlyList<AnalyzerReference> original = project.AnalyzerReferences;
			AnalyzerReference[]? references = null;
			for (int i = 0; i < original.Count; i++)
			{
				if (original[i] is AnalyzerFileReference { FullPath: string path }
					&& (SnapshotFiles.IsInside(path, solutionFolder) || !IsInstalled(path, installedFolders)))
				{
					loader ??= new AnalyzerLoader();
					references ??= [.. original];
					references[i] = new AnalyzerFileReference(path, loader);
				}
			}

			if (references is not null)
			{
				result = result.WithProjectAnalyzerReferences(project.Id, references);
			}
		}

		if (loader is not null)
		{
			// An analyzer that the solution builds can also depend on an assembly from a package.
			foreach (Project project in solution.Projects)
			{
				foreach (AnalyzerReference analyzer in project.AnalyzerReferences)
				{
					if (analyzer is AnalyzerFileReference { FullPath: string path })
					{
						loader.AddDependencyLocation(path);
					}
				}
			}
		}

		return (result, loader);
	}

	/// <inheritdoc/>
	public void AddDependencyLocation(string fullPath)
	{
		string name = Path.GetFileNameWithoutExtension(fullPath);
		lock (_lock)
		{
			ref SortedSet<string>? paths = ref CollectionsMarshal.GetValueRefOrAddDefault(_paths, name, out _);
			paths ??= new SortedSet<string>(SnapshotFiles.PathComparer);
			_ = paths.Add(fullPath);
		}
	}

	/// <summary>
	/// Lets the runtime unload the assemblies.
	/// </summary>
	/// <remarks>
	/// That happens during a later garbage collection, when nothing refers to them anymore.
	/// </remarks>
	public void Dispose()
	{
		lock (_lock)
		{
			if (_disposed)
			{
				return;
			}

			_disposed = true;
			foreach (AssemblyLoadContext context in _contexts.Values)
			{
				context.Unload();
			}

			_contexts.Clear();
		}
	}

	/// <inheritdoc/>
	/// <exception cref="ObjectDisposedException">Thrown when this instance has been disposed.</exception>
	public Assembly LoadFromPath(string fullPath)
	{
		// Loading by name gives the analyzer the assembly of the compiler if they are the same.
		AssemblyName name = AssemblyName.GetAssemblyName(fullPath);

		return this.GetContext(Path.GetDirectoryName(fullPath)!).LoadFromAssemblyName(name);
	}

	/// <summary>
	/// Finds the file to load an assembly from, while the lock is held.
	/// </summary>
	/// <remarks>
	/// These are the same rules that Roslyn uses. It only considers files that are listed as analyzers, and prefers one from
	/// the same folder, then one with exactly the requested version, and then the one with the highest version.
	/// </remarks>
	/// <param name="name">The name of the assembly.</param>
	/// <param name="folder">The full path of the folder that the assembly that needs it is in.</param>
	/// <returns>The full path, or <see langword="null"/> if there is none.</returns>
	private string? FindFile(AssemblyName name, string folder)
	{
		if (!_paths.TryGetValue(name.Name!, out SortedSet<string>? paths))
		{
			return null;
		}

		string neighbor = Path.Combine(folder, name.Name + ".dll");
		if (paths.Contains(neighbor))
		{
			return neighbor;
		}

		string? best = null;
		Version? bestVersion = null;
		foreach (string path in paths)
		{
			Version? version;
			try
			{
				version = AssemblyName.GetAssemblyName(path).Version;
			}
			catch (Exception exception) when (exception is BadImageFormatException || TrackedFile.IsReadError(exception))
			{
				continue;
			}

			if (version == name.Version)
			{
				return path;
			}

			if (best is null || version > bestVersion)
			{
				best = path;
				bestVersion = version;
			}
		}

		return best;
	}

	/// <summary>
	/// Gets the context for the assemblies of a folder.
	/// </summary>
	/// <param name="folder">The full path of the folder.</param>
	/// <returns>The same context each time.</returns>
	/// <exception cref="ObjectDisposedException">Thrown when this instance has been disposed.</exception>
	private AssemblyLoadContext GetContext(string folder)
	{
		lock (_lock)
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			ref AssemblyLoadContext? context = ref CollectionsMarshal.GetValueRefOrAddDefault(_contexts, folder, out _);
			if (context is null)
			{
				context = new AssemblyLoadContext(folder, isCollectible: true);

				// The runtime only asks after it has looked in the default context. That makes analyzers use the same Roslyn and the
				// same .NET libraries as SymNet, even if their own folder has a copy.
				context.Resolving += (requester, name) => this.Resolve(requester, name, folder);
				context.ResolvingUnmanagedDll += (_, name) => this.ResolveLibrary(name, folder);
			}

			return context;
		}
	}

	/// <summary>
	/// Loads an assembly that the default context doesn't have.
	/// </summary>
	/// <param name="context">The context that needs it.</param>
	/// <param name="name">The name of the assembly.</param>
	/// <param name="folder">The full path of the folder that the context is for.</param>
	/// <returns>The assembly, or <see langword="null"/> if there is no file for it.</returns>
	private Assembly? Resolve(AssemblyLoadContext context, AssemblyName name, string folder)
	{
		// Two projects can need the same assembly at once, and a context accepts each name only once.
		lock (_lock)
		{
			foreach (Assembly assembly in context.Assemblies)
			{
				AssemblyName loaded = assembly.GetName();
				if (string.Equals(loaded.Name, name.Name, StringComparison.OrdinalIgnoreCase)
					&& string.Equals(loaded.CultureName ?? "", name.CultureName ?? "", StringComparison.OrdinalIgnoreCase))
				{
					return assembly;
				}
			}

			string? path;
			if (string.IsNullOrEmpty(name.CultureName))
			{
				path = this.FindFile(name, folder);
			}
			else
			{
				// Translated resources are in a folder inside that of their assembly. Without them, .NET uses the neutral ones.
				path = Path.Combine(folder, name.CultureName, name.Name + ".dll");
				path = File.Exists(path) ? path : null;
			}

			if (path is null)
			{
				return null;
			}

			using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

			return context.LoadFromStream(stream);
		}
	}

	/// <summary>
	/// Loads a library that isn't a .NET assembly.
	/// </summary>
	/// <param name="name">The name of the library, as the code that uses it has it.</param>
	/// <param name="folder">The full path of the folder of the assembly that needs it.</param>
	/// <returns>The handle of the library, or zero if it isn't listed as an analyzer.</returns>
	private nint ResolveLibrary(string name, string folder)
	{
		string path = Path.Combine(folder, name + ".dll");
		bool isListed;
		lock (_lock)
		{
			isListed = _paths.TryGetValue(name, out SortedSet<string>? paths) && paths.Contains(path);
		}

		return isListed ? NativeLibrary.Load(path) : 0;
	}

	/// <summary>
	/// Determines whether a file belongs to a NuGet package or to an installation of .NET, whose files never change.
	/// </summary>
	/// <remarks>
	/// An unusual package or installation isn't recognized. Its analyzers are then loaded again with every solution, which takes
	/// longer but is never wrong.
	/// </remarks>
	/// <param name="path">The full path of the file.</param>
	/// <param name="installedFolders">What is already known about folders, which this method adds to.</param>
	/// <returns><see langword="true"/> if it does; otherwise, <see langword="false"/>.</returns>
	private static bool IsInstalled(string path, Dictionary<string, bool> installedFolders)
	{
		string? folder = Path.GetDirectoryName(path);
		if (folder is null)
		{
			return false;
		}

		if (!installedFolders.TryGetValue(folder, out bool isInstalled))
		{
			isInstalled = File.Exists(Path.Combine(folder, NUGET_PACKAGE_FILE))
				|| File.Exists(Path.Combine(folder, s_dotnetFile))
				|| IsInstalled(folder, installedFolders);
			installedFolders.Add(folder, isInstalled);
		}

		return isInstalled;
	}
}
