using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Tests what a client learns about changed files, through a server of its own for a solution that it changes.
/// </summary>
public sealed class McpFreshnessTests : IAsyncLifetime
{
	private McpClient? _client;
	private string? _folder;

	private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

	private McpClient Client => _client ?? throw new InvalidOperationException("The client isn't connected.");

	public async ValueTask InitializeAsync()
	{
		string solutionPath = await FixtureSolutions.CopyAsync(FixtureSolutions.Changing, "McpFreshness", CancellationToken);
		_folder = Path.GetDirectoryName(solutionPath)!;
		_client = await McpClient.CreateAsync(
			new StdioClientTransport(new StdioClientTransportOptions
			{
				Command = "dotnet",
				Arguments = [typeof(SolutionHost).Assembly.Location, solutionPath],
			}),
			cancellationToken: CancellationToken);
	}

	public async ValueTask DisposeAsync()
	{
		if (_client is not null)
		{
			await _client.DisposeAsync();
		}
	}

	[Fact]
	public async Task Client_sees_that_answers_are_outdated_until_it_reloads_the_solution()
	{
		object typeId = new { project = new { path = "App/App.csproj", targetFramework = "net11.0" }, documentationId = "T:App.Screen" };
		(string Tool, Dictionary<string, object?> Arguments)[] calls =
		[
			("find_implementations", new() { ["typeId"] = typeId }),
			("find_members", new() { ["name"] = "Engine" }),
			("find_references", new() { ["symbolId"] = typeId }),
			("find_types", new() { ["name"] = "Screen" }),
			("get_type_members", new() { ["typeId"] = typeId }),
		];

		// Before: nothing says that the answers are up to date, because nothing can prove it.
		string[] before = [.. await this.CallAllAsync(calls)];
		Assert.All(before, static answer => Assert.EndsWith("\"loadProblemCount\":0}", answer));
		string overview = await this.CallAsync("list_projects");
		Assert.EndsWith("\"loadWarnings\":[]}", overview);

		await File.AppendAllTextAsync(Path.Combine(_folder!, "App", "Screen.cs"), "public class Added;\n", CancellationToken);
		await File.WriteAllTextAsync(Path.Combine(_folder!, "App", "Popup.cs"), "public class Popup;\n", CancellationToken);

		// The server promises to know about a change after this long.
		await Task.Delay(SolutionHost.MaxDetectionDelay * 2, CancellationToken);

		// After: the same answers, with one more field.
		string[] after = [.. await this.CallAllAsync(calls)];
		Assert.Equal(before.Select(static answer => $"{answer[..^1]},\"freshness\":\"Stale\"}}"), after);
		Assert.EndsWith(
			"""
			"loadWarnings":[],"freshness":"Stale","fileChanges":{"totalChanges":2,"changes":[
			{"file":"App/Screen.cs","change":"Modified"},
			{"file":"App/Popup.cs","change":"Added","isPossible":true}],
			"totalUnverified":0,"unverified":[]}}
			""".ReplaceLineEndings(""),
			await this.CallAsync("list_projects"));
		CallToolResult failed = await this.Client.CallToolAsync(
			"get_type_members",
			new Dictionary<string, object?>
			{
				["typeId"] = new { project = new { path = "App/App.csproj", targetFramework = "net11.0" }, documentationId = "T:Added" },
			},
			cancellationToken: CancellationToken);
		Assert.True(failed.IsError);
		Assert.Contains("Reload the solution", Assert.IsType<TextContentBlock>(Assert.Single(failed.Content)).Text);

		// After a reload: a new snapshot, with nothing left of the old one's changes.
		string reloaded = await this.CallAsync("reload_solution");
		Assert.EndsWith("\"loadWarnings\":[]}", reloaded);
		Assert.Equal(before, await this.CallAllAsync(calls));
		Assert.Contains("\"totalMatches\":1", await this.CallAsync("find_types", new() { ["name"] = "Popup" }));
	}

	[Fact]
	public async Task Client_is_told_what_freshness_means_and_what_to_do_about_it()
	{
		IList<McpClientTool> tools = await this.Client.ListToolsAsync(cancellationToken: CancellationToken);
		string instructions = this.Client.ServerInstructions!.ReplaceLineEndings(" ");
		string overview = tools.Single(static tool => tool.Name == "list_projects").Description;
		string reload = tools.Single(static tool => tool.Name == "reload_solution").Description;

		Assert.All(Enum.GetNames<Freshness>(), name => Assert.Contains(name, instructions));
		Assert.Contains("no change was detected, not that there is none", instructions);
		Assert.Contains("Call reload_solution", instructions);
		Assert.Contains("fileChanges", overview);
		Assert.Contains("isPossible", overview);
		Assert.Contains("freshness", reload);
	}

	private async Task<List<string>> CallAllAsync((string Tool, Dictionary<string, object?> Arguments)[] calls)
	{
		List<string> answers = [];
		foreach ((string tool, Dictionary<string, object?> arguments) in calls)
		{
			answers.Add(await this.CallAsync(tool, arguments));
		}

		return answers;
	}

	private async Task<string> CallAsync(string tool, Dictionary<string, object?>? arguments = null)
	{
		CallToolResult result = await this.Client.CallToolAsync(tool, arguments, cancellationToken: CancellationToken);
		string text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
		Assert.False(result.IsError ?? false, text);
		using JsonDocument json = JsonDocument.Parse(text);

		return json.RootElement.GetRawText();
	}
}
