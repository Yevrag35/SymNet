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
		using JsonDocument implementations = await this.CallAsync("find_implementations", new() { ["typeId"] = id });

		Assert.Equal(1, members.RootElement.GetProperty("members").GetArrayLength());
		JsonElement implementation = Assert.Single(implementations.RootElement.GetProperty("implementations").EnumerateArray());
		Assert.Equal("Shapes.Circle", implementation.GetProperty("type").GetProperty("name").GetString());
		Assert.True(implementation.GetProperty("isDirect").GetBoolean());
		Assert.Equal(0, implementation.GetProperty("inheritedFrom").GetArrayLength());
	}

	[Fact]
	public async Task Client_can_find_derived_classes_and_pass_their_ids_on_unchanged()
	{
		using JsonDocument types = await this.CallAsync("find_types", new() { ["name"] = "Brush", ["exactOnly"] = true });
		JsonElement id = Assert.Single(types.RootElement.GetProperty("types").EnumerateArray()).GetProperty("id");

		using JsonDocument derived = await this.CallAsync("find_implementations", new() { ["typeId"] = id });

		// An agent pays for every character, so this fails when an answer gets longer without a decision to do that.
		Assert.Equal(
			"""
			{"type":{"id":{"project":{"path":"Rendering/Rendering.csproj","targetFramework":"net11.0"},
			"documentationId":"T:Rendering.Brush"},"name":"Rendering.Brush","kind":"Class","accessibility":"Public",
			"locations":[{"file":"Rendering/Brushes.cs","line":3}]},"totalImplementations":2,"totalDirect":1,"implementations":[
			{"type":{"id":{"project":{"path":"Rendering/Rendering.csproj","targetFramework":"net11.0"},
			"documentationId":"T:Rendering.Pencil"},"name":"Rendering.Pencil","kind":"Class","accessibility":"Public",
			"locations":[{"file":"Rendering/Brushes.cs","line":7}]},"isDirect":true,"inheritedFrom":[]},
			{"type":{"id":{"project":{"path":"Rendering/Rendering.csproj","targetFramework":"net11.0"},
			"documentationId":"T:Rendering.Crayon"},"name":"Rendering.Crayon","kind":"Class","accessibility":"Public",
			"locations":[{"file":"Rendering/Brushes.cs","line":11}]},"isDirect":false,"inheritedFrom":[
			{"id":{"project":{"path":"Rendering/Rendering.csproj","targetFramework":"net11.0"},
			"documentationId":"T:Rendering.Pencil"},"name":"Rendering.Pencil","kind":"Class","accessibility":"Public",
			"locations":[{"file":"Rendering/Brushes.cs","line":7}]}]}],"loadProblemCount":0}
			""".ReplaceLineEndings(""),
			derived.RootElement.GetRawText());

		// The class that an indirect one comes through is where to continue, and other tools accept it too.
		JsonElement parentId = derived.RootElement.GetProperty("implementations")[1].GetProperty("inheritedFrom")[0].GetProperty("id");
		using JsonDocument children = await this.CallAsync("find_implementations", new() { ["typeId"] = parentId });
		using JsonDocument members = await this.CallAsync("get_type_members", new() { ["typeId"] = parentId });
		using JsonDocument references = await this.CallAsync("find_references", new() { ["symbolId"] = parentId });
		JsonElement child = Assert.Single(children.RootElement.GetProperty("implementations").EnumerateArray());
		Assert.Equal("Rendering.Crayon", child.GetProperty("type").GetProperty("name").GetString());
		Assert.True(child.GetProperty("isDirect").GetBoolean());
		Assert.Equal(parentId.GetRawText(), members.RootElement.GetProperty("type").GetProperty("id").GetRawText());
		Assert.Equal(1, references.RootElement.GetProperty("totalReferences").GetInt32());
	}

	[Fact]
	public async Task Client_can_limit_implementations_without_losing_count_of_them()
	{
		SymbolIdentity id = new(new ProjectIdentity("Rendering/Rendering.csproj", "net11.0"), "T:Rendering.Brush");

		using JsonDocument first = await this.CallAsync("find_implementations", new() { ["typeId"] = id, ["maxResults"] = 1 });
		using JsonDocument direct = await this.CallAsync("find_implementations", new() { ["typeId"] = id, ["directOnly"] = true });
		CallToolResult failed = await _client.CallToolAsync(
			"find_implementations",
			new Dictionary<string, object?> { ["typeId"] = id, ["maxResults"] = 0 },
			cancellationToken: TestContext.Current.CancellationToken);

		// The direct class comes first, so both ways leave out the other one.
		Assert.Equal(first.RootElement.GetRawText(), direct.RootElement.GetRawText());
		JsonElement only = Assert.Single(direct.RootElement.GetProperty("implementations").EnumerateArray());
		Assert.Equal("Rendering.Pencil", only.GetProperty("type").GetProperty("name").GetString());
		Assert.Equal(2, direct.RootElement.GetProperty("totalImplementations").GetInt32());
		Assert.Equal(1, direct.RootElement.GetProperty("totalDirect").GetInt32());
		Assert.True(failed.IsError);
		Assert.Contains("must be at least one", Assert.IsType<TextContentBlock>(Assert.Single(failed.Content)).Text);
	}

	[Fact]
	public async Task Client_sees_that_implementations_need_the_id_of_an_interface_or_a_class()
	{
		IList<McpClientTool> tools = await _client.ListToolsAsync(
			cancellationToken: TestContext.Current.CancellationToken);
		McpClientTool tool = tools.Single(static tool => tool.Name == "find_implementations");
		JsonElement typeId = tool.JsonSchema.GetProperty("properties").GetProperty("typeId");
		CallToolResult failed = await _client.CallToolAsync(
			"find_implementations",
			new Dictionary<string, object?>
			{
				["typeId"] = new SymbolIdentity(new ProjectIdentity("Rendering/Rendering.csproj", "net11.0"), "T:Rendering.Size"),
			},
			cancellationToken: TestContext.Current.CancellationToken);

		Assert.Equal(["typeId"], tool.JsonSchema.GetProperty("required").EnumerateArray().Select(static name => name.GetString()));
		JsonElement properties = tool.JsonSchema.GetProperty("properties");
		Assert.Equal(
			["typeId", "directOnly", "maxResults"],
			properties.EnumerateObject().Select(static property => property.Name));
		Assert.False(properties.GetProperty("directOnly").GetProperty("default").GetBoolean());
		Assert.Equal(50, properties.GetProperty("maxResults").GetProperty("default").GetInt32());
		Assert.Contains("whatever directOnly and maxResults", tool.Description);
		Assert.Contains("an interface or a class", typeId.GetProperty("description").GetString());
		Assert.Contains("derive from a class", tool.Description);
		Assert.Contains("derived classes", _client.ServerInstructions);
		Assert.True(failed.IsError);
		Assert.Contains(
			"'Rendering.Size' is neither an interface nor a class",
			Assert.IsType<TextContentBlock>(Assert.Single(failed.Content)).Text);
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

		// A location only says this when it is true, as every other answer does.
		Assert.Equal(
			["none", "True"],
			type.GetProperty("locations").EnumerateArray()
				.Select(static location => location.TryGetProperty("isSourceGenerated", out JsonElement value)
					? value.GetBoolean().ToString()
					: "none")
				.OrderByDescending(static value => value, StringComparer.Ordinal));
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
	public async Task Client_gets_partial_matches_of_a_type_unless_it_asks_for_exact_ones()
	{
		using JsonDocument all = await this.CallAsync("find_types", new() { ["name"] = "Circle" });
		using JsonDocument exact = await this.CallAsync("find_types", new() { ["name"] = "circle", ["exactOnly"] = true });
		JsonElement[] types = [.. exact.RootElement.GetProperty("types").EnumerateArray()];

		Assert.Equal(5, all.RootElement.GetProperty("totalMatches").GetInt32());
		Assert.Equal(3, all.RootElement.GetProperty("totalExactMatches").GetInt32());
		Assert.Equal(5, all.RootElement.GetProperty("types").GetArrayLength());
		Assert.Equal(3, exact.RootElement.GetProperty("totalMatches").GetInt32());
		Assert.Equal(3, exact.RootElement.GetProperty("totalExactMatches").GetInt32());
		Assert.Equal(
			all.RootElement.GetProperty("types").EnumerateArray().Take(3).Select(static type => type.GetRawText()),
			types.Select(static type => type.GetRawText()));

		// Each of them has the same name, so only its own ID leads back to it.
		foreach (JsonElement type in types)
		{
			using JsonDocument members = await this.CallAsync("get_type_members", new() { ["typeId"] = type.GetProperty("id") });
			Assert.Equal(type.GetRawText(), members.RootElement.GetProperty("type").GetRawText());
		}
	}

	[Fact]
	public async Task Client_sees_how_many_types_the_limit_left_out()
	{
		using JsonDocument all = await this.CallAsync("find_types", new() { ["name"] = "Circle", ["maxResults"] = 1 });
		using JsonDocument exact = await this.CallAsync(
			"find_types",
			new() { ["name"] = "Circle", ["exactOnly"] = true, ["maxResults"] = 1 });

		Assert.Equal((5, 3, 1), Count(all));
		Assert.Equal((3, 3, 1), Count(exact));

		static (int Matches, int ExactMatches, int Returned) Count(JsonDocument result)
		{
			return (
				result.RootElement.GetProperty("totalMatches").GetInt32(),
				result.RootElement.GetProperty("totalExactMatches").GetInt32(),
				result.RootElement.GetProperty("types").GetArrayLength());
		}
	}

	[Fact]
	public async Task Client_sees_that_a_search_for_types_only_needs_a_name()
	{
		IList<McpClientTool> tools = await _client.ListToolsAsync(
			cancellationToken: TestContext.Current.CancellationToken);
		McpClientTool tool = tools.Single(static tool => tool.Name == "find_types");
		JsonElement properties = tool.JsonSchema.GetProperty("properties");

		Assert.Equal(["name"], tool.JsonSchema.GetProperty("required").EnumerateArray().Select(static name => name.GetString()));
		Assert.Equal("boolean", properties.GetProperty("exactOnly").GetProperty("type").GetString());
		Assert.False(properties.GetProperty("exactOnly").GetProperty("default").GetBoolean());
		Assert.Equal(50, properties.GetProperty("maxResults").GetProperty("default").GetInt32());
		Assert.Contains("totalExactMatches", tool.Description);
	}

	[Fact]
	public async Task Types_leave_out_what_does_not_apply()
	{
		using JsonDocument result = await this.CallAsync("find_types", new() { ["name"] = "Layer" });

		// An agent pays for every character, so this fails when an answer gets longer without a decision to do that.
		Assert.Equal(
			"""
			{"totalMatches":1,"totalExactMatches":1,"types":[{"id":{"project":{"path":"Rendering/Rendering.csproj",
			"targetFramework":"net11.0"},"documentationId":"T:Rendering.Canvas.Layer`1"},
			"name":"Rendering.Canvas.Layer<TShape>","kind":"Class","accessibility":"Public",
			"locations":[{"file":"Rendering/Canvas.cs","line":11}]}],"loadProblemCount":0}
			""".ReplaceLineEndings(""),
			result.RootElement.GetRawText());
	}

	[Fact]
	public async Task Client_can_find_a_member_by_name_and_pass_its_id_on_unchanged()
	{
		using JsonDocument members = await this.CallAsync("find_members", new() { ["name"] = "Level", ["kind"] = "Property" });
		JsonElement member = Assert.Single(members.RootElement.GetProperty("members").EnumerateArray());

		using JsonDocument references = await this.CallAsync(
			"find_references",
			new() { ["symbolId"] = member.GetProperty("id") });

		Assert.Equal(member.GetProperty("id").GetRawText(), references.RootElement.GetProperty("symbol").GetRawText());
		Assert.Equal(1, references.RootElement.GetProperty("totalReferences").GetInt32());
	}

	[Fact]
	public async Task Client_can_tell_members_of_file_local_types_apart()
	{
		using JsonDocument members = await this.CallAsync("find_members", new() { ["name"] = "FromB" });
		JsonElement member = Assert.Single(members.RootElement.GetProperty("members").EnumerateArray());

		Assert.Equal("Rendering/FileLocalB.cs", member.GetProperty("id").GetProperty("sourceFile").GetString());
	}

	[Fact]
	public async Task Client_sees_how_many_members_the_limit_left_out()
	{
		using JsonDocument result = await this.CallAsync("find_members", new() { ["name"] = "Describe", ["maxResults"] = 2 });

		Assert.Equal(8, result.RootElement.GetProperty("totalMatches").GetInt32());
		Assert.Equal(8, result.RootElement.GetProperty("totalExactMatches").GetInt32());
		Assert.Equal(2, result.RootElement.GetProperty("members").GetArrayLength());
	}

	[Fact]
	public async Task Client_sees_the_kinds_that_a_search_for_members_accepts()
	{
		IList<McpClientTool> tools = await _client.ListToolsAsync(
			cancellationToken: TestContext.Current.CancellationToken);
		JsonElement schema = tools.Single(static tool => tool.Name == "find_members").JsonSchema;

		Assert.Equal(
			["Constructor", "Event", "Field", "Method", "Operator", "Property"],
			schema.GetProperty("properties").GetProperty("kind").GetProperty("enum").EnumerateArray()
				.Where(static kind => kind.ValueKind == JsonValueKind.String)
				.Select(static kind => kind.GetString()));
		Assert.Equal(["name"], schema.GetProperty("required").EnumerateArray().Select(static name => name.GetString()));
		Assert.Contains("find_members when you know the name of a member but not its type", _client.ServerInstructions);
	}

	[Fact]
	public async Task Members_leave_out_what_does_not_apply()
	{
		using JsonDocument result = await this.CallAsync("find_members", new() { ["name"] = "_limit" });

		// An agent pays for every character, so this fails when an answer gets longer without a decision to do that.
		Assert.Equal(
			"""
			{"totalMatches":1,"totalExactMatches":1,"members":[{"id":{"project":{"path":"Rendering/Rendering.csproj",
			"targetFramework":"net11.0"},"documentationId":"F:Rendering.Gauge._limit"},"containingType":"Rendering.Gauge",
			"kind":"Field","signature":"private readonly double _limit",
			"locations":[{"file":"Rendering/Gauge-Implementation.cs","line":5}]}],"loadProblemCount":0}
			""".ReplaceLineEndings(""),
			result.RootElement.GetRawText());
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
	public async Task Client_is_told_that_a_pattern_dependency_is_not_a_call()
	{
		IList<McpClientTool> tools = await _client.ListToolsAsync(
			cancellationToken: TestContext.Current.CancellationToken);
		string description = tools.Single(static tool => tool.Name == "find_references").Description.ReplaceLineEndings(" ");

		Assert.Contains($"{nameof(ReferenceUsage.PatternDependency)} is neither a read nor a call", description);

		// Removing the member doesn't have to break the code.
		Assert.Contains("can stop compiling, or use another member that fits", description);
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
				("find_members", true),
				("find_references", true),
				("find_types", true),
				("get_documentation", true),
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
