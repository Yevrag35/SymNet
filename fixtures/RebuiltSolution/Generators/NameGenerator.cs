using Microsoft.CodeAnalysis;
using Phrases;

namespace Generators;

[Generator]
public sealed class NameGenerator : IIncrementalGenerator
{
	public void Initialize(IncrementalGeneratorInitializationContext context)
	{
		// One name is from this assembly, and one from another that can be built without this one. Tests change both.
		context.RegisterSourceOutput(context.CompilationProvider, static (output, _) => output.AddSource(
			"Names.g.cs",
			$"namespace App;\n\npublic class Catalog;\n\npublic class FirstDraft : Catalog;\n\npublic class {Phrase.Text} : Catalog;\n"));
	}
}
