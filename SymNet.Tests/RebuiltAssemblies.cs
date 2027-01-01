using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace SymNet.Tests;

/// <summary>
/// Represents a copy of the rebuilt solution whose source generator, and the assembly that it uses, are compiled by the test
/// itself. That takes much less time than a build, and writes the files to the same places.
/// </summary>
internal sealed class RebuiltAssemblies
{
	private static readonly MetadataReference[] s_references =
		[GetReference("System.Runtime"), GetReference("System.Private.CoreLib"), GetReference("netstandard")];

	public string Folder { get; }

	public string Generator { get; }

	public string Phrases { get; }

	public string SolutionPath { get; }

	private RebuiltAssemblies(string solutionPath)
	{
		this.Folder = Path.GetDirectoryName(solutionPath)!;
		this.SolutionPath = solutionPath;
		this.Generator = Path.Combine(this.Folder, "Generators", "bin", "Debug", "netstandard2.0", "Generators.dll");
		this.Phrases = Path.Combine(this.Folder, "Phrases", "bin", "Debug", "netstandard2.0", "Phrases.dll");
	}

	/// <summary>
	/// Copies the solution and compiles the assemblies from its unchanged source.
	/// </summary>
	public static async Task<RebuiltAssemblies> CreateAsync(string name)
	{
		RebuiltAssemblies result = new(
			await FixtureSolutions.CopyAsync(FixtureSolutions.Rebuilt, name, TestContext.Current.CancellationToken));
		result.CompilePhrases("FirstPhrase");
		result.CompileGenerator("FirstDraft");

		return result;
	}

	public void CompileGenerator(string typeName)
	{
		this.CompileGenerator(source => source.Replace("FirstDraft", typeName));
	}

	public void CompileGenerator(Func<string, string> change, string? path = null)
	{
		Compile(
			path ?? this.Generator,
			change(File.ReadAllText(Path.Combine(this.Folder, "Generators", "NameGenerator.cs"))),
			GetReference("Microsoft.CodeAnalysis"),
			GetReference("System.Collections.Immutable"),
			MetadataReference.CreateFromFile(this.Phrases));
	}

	/// <summary>
	/// Compiles the source generator with a statement that it runs each time, before it generates anything.
	/// </summary>
	/// <remarks>
	/// The statement can use <c>output</c>, <c>compilation</c>, and the members of <c>Reports</c>.
	/// </remarks>
	public void CompileGeneratorThatRuns(string statement)
	{
		this.CompileGenerator(source => source
			.Replace("(output, _)", "(output, compilation)")
			.Replace("\"Names.g.cs\",", "GetName(output, compilation),")
			.Replace(
				"public void Initialize",
				$$"""
				private static string GetName(SourceProductionContext output, Compilation compilation)
					{
						{{statement}}

						return "Names.g.cs";
					}

					public void Initialize
				""")
			+ """

			public sealed class NotReadyException(string message) : System.Exception(message);

			public static class NotReady
			{
				static NotReady()
				{
					throw new NotReadyException("It can't start.");
				}
			}

			public static class Reports
			{
				public static Diagnostic Create(string id, DiagnosticSeverity severity, Location location)
				{
					return Diagnostic.Create(new DiagnosticDescriptor(id, "Title", "It says so {0}.", "Test", severity, true), location, "itself");
				}

				public static Location Find(Compilation compilation, string text)
				{
					foreach (SyntaxTree tree in compilation.SyntaxTrees)
					{
						int start = tree.ToString().IndexOf(text, System.StringComparison.Ordinal);
						if (start >= 0)
						{
							return Location.Create(tree, new Microsoft.CodeAnalysis.Text.TextSpan(start, text.Length));
						}
					}

					return Location.None;
				}
			}
			""");
	}

	public void CompilePhrases(string typeName, string? path = null, string version = "0.0.0.0")
	{
		Compile(
			path ?? this.Phrases,
			$"[assembly: System.Reflection.AssemblyVersion(\"{version}\")]\n"
				+ File.ReadAllText(Path.Combine(this.Folder, "Phrases", "Phrase.cs")).Replace("FirstPhrase", typeName));
	}

	/// <summary>
	/// Compiles an assembly whose name is that of its file. Its version is always the same, unless the source sets one.
	/// </summary>
	public static void Compile(string path, string source, params MetadataReference[] references)
	{
		CSharpCompilation compilation = CSharpCompilation.Create(
			Path.GetFileNameWithoutExtension(path),
			[CSharpSyntaxTree.ParseText(source)],
			[.. s_references, .. references],
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, deterministic: true));
		_ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		using FileStream stream = File.Create(path);
		EmitResult result = compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
		Assert.True(result.Success, string.Join('\n', result.Diagnostics));
	}

	private static PortableExecutableReference GetReference(string name)
	{
		return MetadataReference.CreateFromFile(Assembly.Load(name).Location);
	}
}
