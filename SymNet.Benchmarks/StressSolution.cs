using SymNet.Analysis;

namespace SymNet.Benchmarks;

/// <summary>
/// Provides a generated solution that is far worse for a reference search, and for a question about documentation, than real code
/// is.
/// </summary>
/// <remarks>
/// <para>
/// It has 60,000 methods. Each of them calls <c>Tool.Common</c>, one of ten <c>Tool.Popular</c> methods, and the
/// <c>Reset</c> method of one of a hundred unrelated types. Only thirty of them call <c>Item.Reset</c>.
/// </para>
/// <para>
/// A hierarchy of 200 classes and one of 200 interfaces only have documentation at their roots, and one method has a comment of
/// about 100 KB. Nothing that the reference searches look for is mentioned there, so their results don't depend on it.
/// </para>
/// </remarks>
internal static class StressSolution
{
	private const int FILES = 3000;
	private const int LEVELS = 200;
	private const int METHODS_PER_FILE = 20;
	private const int PARAGRAPHS = 200;
	private const int UNRELATED_TYPES = 100;

	/// <summary>
	/// The project that declares everything that the benchmarks ask about.
	/// </summary>
	public static readonly ProjectIdentity Library = new("Library/Library.csproj", "net11.0");

	/// <summary>
	/// The types and members whose documentation is the most work, in order.
	/// </summary>
	/// <remarks>
	/// The first one isn't documented. It only pays for whatever a question does once.
	/// </remarks>
	public static readonly SymbolIdentity[] Documented =
	[
		new(Library, "T:Library.Item"),
		new(Library, $"M:Library.Level{LEVELS - 1}.Run(System.Int32)"),
		new(Library, $"T:Library.Level{LEVELS - 1}"),
		new(Library, "M:Library.Implementation.Run(System.Int32)"),
		new(Library, "T:Library.Implementation"),
		new(Library, "M:Library.Documented.Run(System.Int32)"),
	];

	/// <summary>
	/// The IDs to search for, in order. The first one also pays for whatever a search only does once.
	/// </summary>
	public static readonly string[] Searches =
	[
		"M:Library.Item.Rare",
		"M:Library.Item.Reset",
		"M:Library.Other7.Reset",
		"M:Library.Item.ToString",
		"M:Library.Tool.Common",
		.. Enumerable.Range(0, 10).Select(static i => $"M:Library.Tool.Popular{i}"),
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
		Write(directory, "Library/Documented.cs", $$"""
			namespace Library;
			{{Repeat(LEVELS, static level => CreateLevel("class", "Level", "public virtual", "public override", level))}}
			{{Repeat(LEVELS, static level => CreateLevel("interface", "ILevel", "", "new", level))}}
			/// <inheritdoc/>
			public class Implementation : ILevel{{LEVELS - 1}}
			{
				public void Run(int value) { }
			}
			public class Documented
			{
				/// <summary>Has a very long comment.</summary>
				/// <remarks>
				{{Repeat(PARAGRAPHS, CreateParagraph)}}
				/// </remarks>
				/// <param name="count">The number of levels to run.</param>
				public void Run(int count) { }
			}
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
	/// Creates the source of a type in a hierarchy that is only documented at its root.
	/// </summary>
	/// <remarks>
	/// The parameter has another name in each type, so that every level also has to change the text that it inherits.
	/// </remarks>
	/// <param name="kind">The keyword that declares the type.</param>
	/// <param name="name">The name of every type in the hierarchy, without its number.</param>
	/// <param name="rootModifiers">The modifiers of the method in the root.</param>
	/// <param name="modifiers">The modifiers of the method in every other type.</param>
	/// <param name="level">The number of the type, which is zero for the root.</param>
	/// <returns>The source.</returns>
	private static string CreateLevel(string kind, string name, string rootModifiers, string modifiers, int level)
	{
		string body = kind == "class" ? " { }" : ";";

		return level == 0
			? $$"""
				/// <summary>Represents the root of a deep hierarchy.</summary>
				/// <remarks>Everything that derives from <see cref="{{name}}0"/> says the same.</remarks>
				public {{kind}} {{name}}0
				{
					/// <summary>Runs every level down to <see cref="{{name}}0"/>.</summary>
					/// <remarks>Nothing runs if <paramref name="value0"/> is zero.</remarks>
					/// <param name="value0">How often to run each level.</param>
					/// <exception cref="ArgumentException">Thrown when <paramref name="value0"/> is negative.</exception>
					{{rootModifiers}} void Run(int value0){{body}}
				}
				"""
			: $$"""
				/// <inheritdoc/>
				public {{kind}} {{name}}{{level}} : {{name}}{{level - 1}}
				{
					{{modifiers}} void Run(int value{{level}}){{body}}
				}
				""";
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
	/// Creates a part of a long comment, with each kind of markup that takes some work.
	/// </summary>
	/// <param name="number">The number of the part, which also decides what it refers to.</param>
	/// <returns>The lines of the comment, which have about 500 characters.</returns>
	private static string CreateParagraph(int number)
	{
		string level = $"Level{number % LEVELS}";

		return $$"""
			/// <para>
			/// Step {{number}} creates a <see cref="{{level}}"/> and calls <see cref="{{level}}.Run"/> with <paramref name="count"/>.
			/// It uses <c>{{level}}</c> in a way that is <see langword="true"/> to its contract, and leaves everything else alone.
			/// </para>
			/// <list type="number">
			/// <item><term>Before</term><description>The level is new.</description></item>
			/// <item><description>The level has run.</description></item>
			/// </list>
			/// <code>
			/// if (count != {{number}})
			/// {
			///     new {{level}}().Run(count);
			/// }
			/// </code>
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
