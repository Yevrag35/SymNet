namespace SymNet.Benchmarks;

/// <summary>
/// Provides a generated solution that is far worse for a reference search than real code is.
/// </summary>
/// <remarks>
/// It has 60,000 methods. Each of them calls <c>Tool.Common</c>, one of ten <c>Tool.Popular</c> methods, and the
/// <c>Reset</c> method of one of a hundred unrelated types. Only thirty of them call <c>Item.Reset</c>.
/// </remarks>
internal static class StressSolution
{
	private const int FILES = 3000;
	private const int METHODS_PER_FILE = 20;
	private const int UNRELATED_TYPES = 100;

	/// <summary>
	/// The IDs to search for, in order. The first one also pays for whatever a search only does once.
	/// </summary>
	public static readonly (string TypeId, string MemberId)[] Searches =
	[
		("T:Library.Item", "M:Library.Item.Rare"),
		("T:Library.Item", "M:Library.Item.Reset"),
		("T:Library.Other7", "M:Library.Other7.Reset"),
		("T:Library.Item", "M:Library.Item.ToString"),
		("T:Library.Tool", "M:Library.Tool.Common"),
		.. Enumerable.Range(0, 10).Select(static i => ("T:Library.Tool", $"M:Library.Tool.Popular{i}")),
	];

	/// <summary>
	/// Writes the solution to the output folder and restores it.
	/// </summary>
	/// <returns>The path of the solution file.</returns>
	/// <exception cref="InvalidOperationException">Thrown when restoring the solution fails.</exception>
	public static string Create()
	{
		string directory = Path.Combine(AppContext.BaseDirectory, "StressSolution");
		string solution = Path.Combine(directory, "Stress.slnx");

		// Without files of its own, the solution would use the build configuration of this repository.
		Write(directory, "Directory.Build.props", "<Project />");
		Write(directory, "Directory.Build.targets", "<Project />");
		Write(directory, "Directory.Packages.props", "<Project />");
		Write(directory, "Stress.slnx", """
			<Solution>
			  <Project Path="App/App.csproj" />
			  <Project Path="Library/Library.csproj" />
			</Solution>
			""");
		Write(directory, "Library/Library.csproj", CreateProject(""));
		Write(directory, "App/App.csproj", CreateProject("""<ProjectReference Include="../Library/Library.csproj" />"""));
		Write(directory, "Library/Library.cs", $$"""
			namespace Library;
			public class Item
			{
				public void Rare() { }
				public void Reset() { }
				public override string ToString() => "";
			}
			public class Tool
			{
				public void Common() { }
				{{Repeat(10, static i => $"public void Popular{i}() {{ }}")}}
			}
			{{Repeat(UNRELATED_TYPES, static i => $"public class Other{i} {{ public void Reset() {{ }} }}")}}
			""");

		for (int i = 0; i < FILES; i++)
		{
			int file = i;
			Write(directory, $"App/C{file}.cs", $$"""
				using Library;
				namespace App;
				public class C{{file}}
				{
					{{Repeat(METHODS_PER_FILE, method => CreateMethod(file, method))}}
				}
				""");
		}

		using Process restore = Process.Start(new ProcessStartInfo("dotnet", ["restore", solution, "-v", "quiet"]))!;
		restore.WaitForExit();

		return restore.ExitCode == 0
			? solution
			: throw new InvalidOperationException("Restoring the generated solution failed.");
	}

	/// <summary>
	/// Creates the source of a method.
	/// </summary>
	/// <param name="file">The number of the file that the method is in.</param>
	/// <param name="method">The number of the method in its file.</param>
	/// <returns>The source.</returns>
	private static string CreateMethod(int file, int method)
	{
		string rare = file % 100 == 0 && method == 0 ? "item.Rare(); item.Reset(); _ = item.ToString();" : "";

		return $$"""
			public int M{{method}}(Tool tool, Item item, Other{{(file + method) % UNRELATED_TYPES}} other, int[] values)
			{
				var found = values.Where(value => value > {{method}}).Select(value => value * 2).ToList();
				foreach (var each in found) { tool.Common(); tool.Popular{{method % 10}}(); other.Reset(); }
				{{rare}}
				return found.Count;
			}
			""";
	}

	/// <summary>
	/// Creates the content of a project file.
	/// </summary>
	/// <param name="item">The item to include.</param>
	/// <returns>The content.</returns>
	private static string CreateProject(string item)
	{
		return $"""
			<Project Sdk="Microsoft.NET.Sdk">
				<PropertyGroup>
					<TargetFramework>net11.0</TargetFramework>
					<ImplicitUsings>enable</ImplicitUsings>
				</PropertyGroup>
				<ItemGroup>{item}</ItemGroup>
			</Project>
			""";
	}

	/// <summary>
	/// Joins numbered pieces of source.
	/// </summary>
	/// <param name="count">The number of pieces.</param>
	/// <param name="create">The function that creates a piece from its number.</param>
	/// <returns>The pieces, each on a line of its own.</returns>
	private static string Repeat(int count, Func<int, string> create)
	{
		return string.Join('\n', Enumerable.Range(0, count).Select(create));
	}

	/// <summary>
	/// Writes a file, along with the folder that it is in.
	/// </summary>
	/// <param name="directory">The solution's folder.</param>
	/// <param name="path">The file's path, relative to that folder.</param>
	/// <param name="content">The content.</param>
	private static void Write(string directory, string path, string content)
	{
		string fullPath = Path.Combine(directory, path);
		_ = Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
		File.WriteAllText(fullPath, content);
	}
}
