using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Tests the tools as a client sees them, through one server that has the sample solution loaded.
/// </summary>
public sealed class McpServerTests : IClassFixture<McpServerTests.ConnectedClient>
{
	private readonly McpClient _client;

	public McpServerTests(ConnectedClient connected)
	{
		_client = connected.Client;
	}

	[Fact]
	public async Task Client_can_list_the_projects_of_the_solution()
	{
		using JsonDocument result = await this.CallAsync("list_projects");

		Assert.Equal(4, result.RootElement.GetProperty("projects").GetArrayLength());
		Assert.Equal(0, result.RootElement.GetProperty("loadProblems").GetArrayLength());
		Assert.Equal(0, result.RootElement.GetProperty("loadWarnings").GetArrayLength());
	}

	[Fact]
	public async Task Client_can_pass_the_id_from_one_result_to_another_tool()
	{
		using JsonDocument types = await this.CallAsync("find_types", new() { ["name"] = "IShape" });
		JsonElement id = types.RootElement.GetProperty("types").EnumerateArray()
			.Select(static type => type.GetProperty("id"))
			.Single(static id => id.GetProperty("project").GetProperty("path").GetString() == "Shapes/Shapes.csproj"
				&& id.GetProperty("project").GetProperty("targetFramework").GetString() == "net10.0");

		using JsonDocument members = await this.CallAsync("get_type_members", new() { ["typeId"] = id });
		using JsonDocument implementations = await this.CallAsync("find_implementations", new() { ["interfaceId"] = id });

		Assert.Equal(1, members.RootElement.GetProperty("members").GetArrayLength());
		JsonElement implementation = Assert.Single(implementations.RootElement.GetProperty("implementations").EnumerateArray());
		Assert.Equal("Shapes.Circle", implementation.GetProperty("type").GetProperty("name").GetString());
		Assert.True(implementation.GetProperty("isDirect").GetBoolean());
		Assert.Equal(0, implementation.GetProperty("inheritedFrom").GetArrayLength());
	}

	[Fact]
	public async Task Client_can_reload_the_solution()
	{
		using JsonDocument before = await this.CallAsync("list_projects");
		using JsonDocument reloaded = await this.CallAsync("reload_solution");
		using JsonDocument after = await this.CallAsync("list_projects");

		Assert.Equal(4, reloaded.RootElement.GetProperty("projects").GetArrayLength());
		Assert.True(LoadedAt(reloaded) > LoadedAt(before));
		Assert.Equal(LoadedAt(reloaded), LoadedAt(after));

		static DateTimeOffset LoadedAt(JsonDocument overview)
		{
			return overview.RootElement.GetProperty("loadedAt").GetDateTimeOffset();
		}
	}

	[Fact]
	public async Task Results_do_not_escape_the_characters_in_generic_names()
	{
		using JsonDocument types = await this.CallAsync("find_types", new() { ["name"] = "Layer" });
		string json = types.RootElement.GetRawText();

		Assert.Contains("Rendering.Canvas.Layer<TShape>", json);
		Assert.Contains("T:Rendering.Canvas.Layer`1", json);
	}

	[Fact]
	public async Task Client_sees_which_locations_are_source_generated()
	{
		using JsonDocument types = await this.CallAsync("find_types", new() { ["name"] = "LabelParser" });
		JsonElement type = Assert.Single(types.RootElement.GetProperty("types").EnumerateArray());

		Assert.Equal(
			[false, true],
			type.GetProperty("locations").EnumerateArray()
				.Select(static location => location.GetProperty("isSourceGenerated").GetBoolean())
				.Order());
		Assert.Contains("isSourceGenerated", _client.ServerInstructions);
	}

	[Fact]
	public async Task Client_can_find_references_with_the_ids_from_other_results()
	{
		using JsonDocument types = await this.CallAsync("find_types", new() { ["name"] = "Gauge" });
		JsonElement typeId = Assert.Single(types.RootElement.GetProperty("types").EnumerateArray()).GetProperty("id");
		using JsonDocument members = await this.CallAsync("get_type_members", new() { ["typeId"] = typeId });
		JsonElement memberId = members.RootElement.GetProperty("members").EnumerateArray()
			.Select(static member => member.GetProperty("documentationId"))
			.Single(static id => id.GetString() == "P:Rendering.Gauge.Level");
		object symbolId = new { project = typeId.GetProperty("project"), documentationId = memberId };

		using JsonDocument simple = await this.CallAsync("find_references", new() { ["symbolId"] = symbolId });
		using JsonDocument complete = await this.CallAsync(
			"find_references",
			new() { ["symbolId"] = symbolId, ["includeUnresolved"] = true });

		JsonElement project = Assert.Single(simple.RootElement.GetProperty("projects").EnumerateArray());
		JsonElement file = Assert.Single(project.GetProperty("files").EnumerateArray());
		JsonElement container = Assert.Single(file.GetProperty("containers").EnumerateArray());
		JsonElement reference = Assert.Single(container.GetProperty("references").EnumerateArray());
		Assert.Equal("M:Rendering.Gauge.IsFull", container.GetProperty("documentationId").GetString());
		Assert.Equal("public partial bool IsFull() => this.Level >= _limit;", reference.GetProperty("text").GetString());
		Assert.Equal("Read", reference.GetProperty("usage").GetString());

		// A missing list says that nothing looked for these. An empty one says that there are none.
		Assert.False(simple.RootElement.TryGetProperty("unresolved", out _));
		Assert.Equal(0, complete.RootElement.GetProperty("unresolved").GetArrayLength());
	}

	[Fact]
	public async Task References_say_everything_once_and_leave_out_what_does_not_apply()
	{
		using JsonDocument types = await this.CallAsync("find_types", new() { ["name"] = "Gauge" });
		JsonElement typeId = Assert.Single(types.RootElement.GetProperty("types").EnumerateArray()).GetProperty("id");
		object fieldId = new { project = typeId.GetProperty("project"), documentationId = "F:Rendering.Gauge._limit" };

		using JsonDocument result = await this.CallAsync("find_references", new() { ["symbolId"] = fieldId });

		// An agent pays for every character, so this fails when an answer gets longer without a decision to do that.
		Assert.Equal(
			"""
			{"symbol":{"project":{"path":"Rendering/Rendering.csproj","targetFramework":"net11.0"},
			"documentationId":"F:Rendering.Gauge._limit"},"totalReferences":2,
			"projects":[{"project":{"path":"Rendering/Rendering.csproj","targetFramework":"net11.0"},
			"files":[{"file":"Rendering/Gauge-Implementation.cs","containers":[
			{"documentationId":"M:Rendering.Gauge.#ctor(System.Double)",
			"references":[{"line":9,"column":3,"usage":"Write","text":"_limit = limit;"}]},
			{"documentationId":"M:Rendering.Gauge.IsFull",
			"references":[{"line":28,"column":48,"usage":"Read","text":"public partial bool IsFull() => this.Level >= _limit;"}]}
			]}]}],"loadProblemCount":0}
			""".ReplaceLineEndings(""),
			result.RootElement.GetRawText());
	}

	[Fact]
	public async Task Client_is_told_that_no_load_problems_does_not_mean_that_the_solution_compiles()
	{
		IList<McpClientTool> tools = await _client.ListToolsAsync(
			cancellationToken: TestContext.Current.CancellationToken);

		Assert.Contains("doesn't mean that the solution compiles", _client.ServerInstructions);
		Assert.Contains("list_projects says why", _client.ServerInstructions);
		Assert.Contains("can still have compile errors", tools.Single(static tool => tool.Name == "list_projects").Description);
	}

	[Fact]
	public async Task Client_sees_why_a_call_failed()
	{
		CallToolResult result = await _client.CallToolAsync(
			"get_type_members",
			new Dictionary<string, object?>
			{
				["typeId"] = new SymbolIdentity(new ProjectIdentity("Shapes/Shapes.csproj", "net10.0"), "T:Shapes.Hexagon"),
			},
			cancellationToken: TestContext.Current.CancellationToken);

		Assert.True(result.IsError);
		Assert.Contains(
			"doesn't declare a type with the ID 'T:Shapes.Hexagon'",
			Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
	}

	[Fact]
	public async Task Only_reloading_is_not_marked_as_read_only()
	{
		IList<McpClientTool> tools = await _client.ListToolsAsync(
			cancellationToken: TestContext.Current.CancellationToken);

		Assert.Equal(
			[
				("find_implementations", true),
				("find_references", true),
				("find_types", true),
				("get_type_members", true),
				("list_projects", true),
				("reload_solution", false),
			],
			tools
				.Select(static tool => (tool.Name, tool.ProtocolTool.Annotations?.ReadOnlyHint ?? false))
				.OrderBy(static tool => tool.Name, StringComparer.Ordinal));
		Assert.Contains("reload_solution", _client.ServerInstructions);
	}

	private async Task<JsonDocument> CallAsync(
		string tool,
		Dictionary<string, object?>? arguments = null)
	{
		CallToolResult result = await _client.CallToolAsync(
			tool,
			arguments,
			cancellationToken: TestContext.Current.CancellationToken);
		string text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

		Assert.False(result.IsError ?? false, text);

		return JsonDocument.Parse(text);
	}

	/// <summary>
	/// Represents a client that is connected to its own server process.
	/// </summary>
	public sealed class ConnectedClient : IAsyncLifetime
	{
		private McpClient? _client;

		public McpClient Client => _client ?? throw new InvalidOperationException("The client isn't connected.");

		// The unused parameter makes sure that the sample solution is restored before the server loads it.
		public ConnectedClient(SampleSolutionFixture _)
		{
		}

		public async ValueTask InitializeAsync()
		{
			StdioClientTransport transport = new(new StdioClientTransportOptions
			{
				Command = "dotnet",
				Arguments = [typeof(SolutionHost).Assembly.Location, FixtureSolutions.Sample],
			});

			_client = await McpClient.CreateAsync(
				transport,
				cancellationToken: TestContext.Current.CancellationToken);
		}

		public async ValueTask DisposeAsync()
		{
			if (_client is not null)
			{
				await _client.DisposeAsync();
			}
		}
	}
}
