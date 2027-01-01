using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using SymNet.Generators;

namespace SymNet.Tests;

/// <summary>
/// Represents a project in memory that uses the generator, and remembers the generator's state from one run to the next.
/// </summary>
internal sealed class GeneratorRun
{
	public const string Usings = "using System; using System.Text.Json.Serialization; using SymNet.Generators;\n";

	private static readonly CSharpParseOptions s_parseOptions = new(LanguageVersion.Preview);

	private static readonly MetadataReference[] s_references =
	[
		.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
			.Split(Path.PathSeparator)
			.Where(static path => Path.GetFileName(path) is "System.Runtime.dll" or "System.Memory.dll" or "System.Text.Json.dll"
				or "System.Text.Encodings.Web.dll" or "System.Private.CoreLib.dll")
			.Select(static path => MetadataReference.CreateFromFile(path)),
	];

	private CSharpCompilation _compilation;
	private GeneratorDriver _driver;

	private GeneratorRun(CSharpCompilation compilation)
	{
		_compilation = compilation;
		_driver = CSharpGeneratorDriver.Create(
			[new EnumConverterGenerator().AsSourceGenerator()],
			parseOptions: s_parseOptions,
			driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
	}

	public static GeneratorRun Create(string source)
	{
		return new GeneratorRun(CSharpCompilation.Create(
			$"Generated{Guid.NewGuid():N}",
			[Parse(source)],
			s_references,
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				checkOverflow: true,
				nullableContextOptions: NullableContextOptions.Enable)));
	}

	public GeneratorRun Add(string source)
	{
		_compilation = _compilation.AddSyntaxTrees(Parse(source));

		return this;
	}

	public GeneratorRun Replace(string source)
	{
		_compilation = _compilation.ReplaceSyntaxTree(_compilation.SyntaxTrees[0], Parse(source));

		return this;
	}

	public GeneratorDriverRunResult Run()
	{
		_driver = _driver.RunGenerators(_compilation, TestContext.Current.CancellationToken);

		return _driver.GetRunResult();
	}

	public string GetConverter()
	{
		return Assert.Single(this.Run().Results[0].GeneratedSources, static file => file.HintName.EndsWith("Converter.g.cs"))
			.SourceText.ToString();
	}

	/// <summary>
	/// Gets the errors and warnings of the project together with its generated source.
	/// </summary>
	public IEnumerable<Diagnostic> GetProblems()
	{
		return this.Compile().GetDiagnostics(TestContext.Current.CancellationToken)
			.Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);
	}

	/// <summary>
	/// Compiles the project together with its generated source, and loads the result.
	/// </summary>
	public Assembly Load()
	{
		using MemoryStream stream = new();
		EmitResult result = this.Compile().Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
		Assert.True(result.Success, string.Join('\n', result.Diagnostics));
		stream.Position = 0;

		return new AssemblyLoadContext(name: null, isCollectible: true).LoadFromStream(stream);
	}

	private static SyntaxTree Parse(string source)
	{
		return CSharpSyntaxTree.ParseText(Usings + source, s_parseOptions);
	}

	private Compilation Compile()
	{
		return _compilation.AddSyntaxTrees(this.Run().GeneratedTrees);
	}
}
