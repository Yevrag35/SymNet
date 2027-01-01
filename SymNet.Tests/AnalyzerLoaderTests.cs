using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Tests what an assembly can find once it is loaded, with a solution that only exists in memory.
/// </summary>
public sealed class AnalyzerLoaderTests : IDisposable
{
	private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("SymNetTests-");

	public void Dispose()
	{
		_directory.Delete(recursive: true);
	}

	[Fact]
	public void Threads_that_need_the_same_assembly_at_once_get_the_same_one()
	{
		string path = this.Compile("Shared", "public class Shared;");
		for (int i = 0; i < 25; i++)
		{
			(AnalyzerFileReference[] references, AnalyzerLoader loader) = Attach(path);
			using (loader)
			{
				Assembly[] loaded = new Assembly[8];
				_ = Parallel.For(0, loaded.Length, index => loaded[index] = loader.LoadFromPath(references[0].FullPath));

				Assert.Single(loaded.Distinct());
			}
		}
	}

	[Fact]
	public void Translated_resources_are_found_next_to_their_assembly()
	{
		string path = this.Compile("Translated", "public class Translated;");
		_ = this.Compile(
			Path.Combine("de", "Translated.resources"),
			"[assembly: System.Reflection.AssemblyCulture(\"de\")]");
		(AnalyzerFileReference[] references, AnalyzerLoader loader) = Attach(path);
		using (loader)
		{
			Assembly assembly = references[0].GetAssembly();

			Assert.Equal("de", assembly.GetSatelliteAssembly(new CultureInfo("de")).GetName().CultureName);
			Assert.Throws<FileNotFoundException>(() => assembly.GetSatelliteAssembly(new CultureInfo("fr")));
		}
	}

	[Fact]
	public void Libraries_that_are_not_assemblies_are_only_found_if_they_are_listed()
	{
		Assert.SkipUnless(OperatingSystem.IsWindows(), "Roslyn only looks for .dll files.");
		string path = this.Compile("Managed", "public class Managed;");
		string source = Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "System.IO.Compression.Native.dll");
		string listed = Path.Combine(_directory.FullName, "Listed.dll");
		File.Copy(source, listed);
		File.Copy(source, Path.Combine(_directory.FullName, "Unlisted.dll"));
		(AnalyzerFileReference[] references, AnalyzerLoader loader) = Attach(path, listed);
		using (loader)
		{
			Assembly assembly = references[0].GetAssembly();

			Assert.True(NativeLibrary.TryLoad("Listed", assembly, searchPath: null, out nint handle));

			// Nothing else does this, and Windows keeps the file open until then.
			NativeLibrary.Free(handle);
			Assert.False(NativeLibrary.TryLoad("Unlisted", assembly, searchPath: null, out _));
		}
	}

	private static (AnalyzerFileReference[] References, AnalyzerLoader Loader) Attach(params string[] paths)
	{
		using AdhocWorkspace workspace = new();
		Project project = workspace.CurrentSolution.AddProject("Project", "Project", LanguageNames.CSharp);
		(Solution solution, AnalyzerLoader? loader) = AnalyzerLoader.Attach(
			project.WithAnalyzerReferences(paths.Select(static path => new AnalyzerFileReference(path, new NoLoader()))).Solution,
			solutionFolder: Path.Combine(Path.GetTempPath(), "NoSolution") + Path.DirectorySeparatorChar);

		return ([.. solution.Projects.Single().AnalyzerReferences.Cast<AnalyzerFileReference>()], loader!);
	}

	private string Compile(string name, string source)
	{
		string path = Path.Combine(_directory.FullName, name + ".dll");
		RebuiltAssemblies.Compile(path, source);

		return path;
	}

	/// <summary>
	/// Represents the loader of an analyzer that has to be replaced before anything loads it.
	/// </summary>
	private sealed class NoLoader : IAnalyzerAssemblyLoader
	{
		public void AddDependencyLocation(string fullPath)
		{
		}

		public Assembly LoadFromPath(string fullPath)
		{
			throw new InvalidOperationException("The analyzer still has its original loader.");
		}
	}
}
