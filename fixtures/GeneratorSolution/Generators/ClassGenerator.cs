using Microsoft.CodeAnalysis;

namespace Generators;

[Generator]
public sealed class ClassGenerator : IIncrementalGenerator
{
	public void Initialize(IncrementalGeneratorInitializationContext context)
	{
		context.RegisterSourceOutput(context.CompilationProvider, (output, _) =>
		{
			output.AddSource("Refund.g.cs", "namespace Models;\n\npublic class Refund : Order\n{\n}\n");
			output.AddSource("Quote.g.cs", "namespace Models;\n\npartial class Quote : Order\n{\n}\n");
		});
	}
}
