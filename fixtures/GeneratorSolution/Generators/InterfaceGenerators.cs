using Microsoft.CodeAnalysis;

namespace Generators;

[Generator]
public sealed class AuditGenerator : IIncrementalGenerator
{
	public void Initialize(IncrementalGeneratorInitializationContext context)
	{
		InvoiceParts.Add(context, "IApproved", "IArchived", "IAudited");
	}
}

[Generator]
public sealed class TrackingGenerator : IIncrementalGenerator
{
	public void Initialize(IncrementalGeneratorInitializationContext context)
	{
		InvoiceParts.Add(context, "IShipped", "ITracked", "IVersioned");
	}
}

internal static class InvoiceParts
{
	// Each interface gets a file of its own. Six files have 720 possible orders, so a load rarely has the right one by chance.
	public static void Add(IncrementalGeneratorInitializationContext context, params string[] interfaces)
	{
		context.RegisterSourceOutput(context.CompilationProvider, (output, _) =>
		{
			foreach (string name in interfaces)
			{
				output.AddSource($"Invoice.{name}.g.cs", $"namespace Models;\n\npartial class Invoice : {name}\n{{\n}}\n");
			}
		});
	}
}
