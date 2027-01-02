using ModelContextProtocol;
using ModelContextProtocol.Server;
using SymNet.Analysis;
using SymNet.Mcp;

namespace SymNet.Tests;

/// <summary>
/// Tests what the tools do with failures before the MCP SDK turns them into an answer.
/// </summary>
public sealed class SolutionToolsTests
{
	private static readonly SymbolIdentity s_missingType = new(new ProjectIdentity("Core/Core.csproj", "net11.0"), "T:Core.Motor");

	private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Every_tool_passes_on_why_the_solution_cannot_be_loaded()
	{
		using SolutionHost host = new("DoesNotExist.slnx");

		foreach (Task call in CallAll(new SolutionTools(host), CancellationToken))
		{
			// The client only sees the message of this type of exception.
			McpException exception = await Assert.ThrowsAsync<McpException>(() => call);
			Assert.Contains("DoesNotExist.slnx' doesn't exist", exception.Message);
			Assert.Equal(exception.Message, Assert.IsType<AnalysisException>(exception.InnerException).Message);
		}
	}

	[Fact]
	public async Task No_tool_treats_a_canceled_call_as_a_failure()
	{
		using SolutionHost host = new("DoesNotExist.slnx");

		foreach (Task call in CallAll(new SolutionTools(host), new CancellationToken(canceled: true)))
		{
			_ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
			Assert.True(call.IsCanceled);
		}
	}

	[Fact]
	public async Task A_failure_keeps_every_exception_that_led_to_it()
	{
		string solutionPath = await FixtureSolutions.CopyAsync(FixtureSolutions.Changing, "ToolFailures", CancellationToken);
		ManualTime time = new();
		using SolutionHost host = new(solutionPath, time);
		SolutionTools tools = new(host);

		McpException current = await Assert.ThrowsAsync<McpException>(() => tools.GetTypeMembersAsync(s_missingType, CancellationToken));
		AnalysisException reason = Assert.IsType<AnalysisException>(current.InnerException);
		Assert.EndsWith("doesn't declare a type with the ID 'T:Core.Motor'.", reason.Message);
		Assert.Equal(reason.Message, current.Message);
		Assert.Null(reason.InnerException);

		await File.AppendAllTextAsync(
			Path.Combine(Path.GetDirectoryName(solutionPath)!, "Core", "Engine.cs"),
			"\n",
			CancellationToken);
		time.Advance(SolutionHost.MaxDetectionDelay);

		McpException stale = await Assert.ThrowsAsync<McpException>(() => tools.GetTypeMembersAsync(s_missingType, CancellationToken));
		AnalysisException explained = Assert.IsType<AnalysisException>(stale.InnerException);
		Assert.StartsWith($"{reason.Message} Files have changed since the solution was loaded", explained.Message);
		Assert.Equal(explained.Message, stale.Message);
		Assert.Equal(reason.Message, Assert.IsType<AnalysisException>(explained.InnerException).Message);

		// A failed reload says that the old solution is still there, and the tools keep working.
		await File.WriteAllTextAsync(solutionPath, "<Solution><Unclosed", CancellationToken);
		McpException failed = await Assert.ThrowsAsync<McpException>(() => tools.ReloadSolutionAsync(CancellationToken));
		Assert.Contains("loaded before is still in use", failed.Message);
		Assert.Equal(failed.Message, Assert.IsType<AnalysisException>(failed.InnerException).Message);
		Assert.Equal(Freshness.Stale, (await tools.ListProjectsAsync(CancellationToken)).Freshness);
	}

	private static Task[] CallAll(SolutionTools tools, CancellationToken cancellationToken)
	{
		Task[] calls =
		[
			tools.FindImplementationsAsync(s_missingType, cancellationToken),
			tools.FindMembersAsync("Motor", cancellationToken),
			tools.FindReferencesAsync(s_missingType, cancellationToken),
			tools.FindTypesAsync("Motor", cancellationToken),
			tools.GetDocumentationAsync(s_missingType, cancellationToken),
			tools.GetTypeMembersAsync(s_missingType, cancellationToken),
			tools.ListProjectsAsync(cancellationToken),
			tools.ReloadSolutionAsync(cancellationToken),
		];

		// Fails when a tool is added without a call here.
		Assert.Equal(
			typeof(SolutionTools).GetMethods().Count(static method => method.IsDefined(typeof(McpServerToolAttribute))),
			calls.Length);

		return calls;
	}
}
