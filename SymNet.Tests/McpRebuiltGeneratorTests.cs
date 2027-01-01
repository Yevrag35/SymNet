using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Tests that a client can rebuild a source generator while the server that loaded it keeps running.
/// </summary>
public sealed class McpRebuiltGeneratorTests
{
	private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Client_sees_what_a_rebuilt_generator_writes_without_restarting_the_server()
	{
		string solutionPath = await FixtureSolutions.CopyAsync(FixtureSolutions.Rebuilt, "McpRebuiltGenerator", CancellationToken);
		string folder = Path.GetDirectoryName(solutionPath)!;
		await FixtureSolutions.BuildAsync(solutionPath, CancellationToken);
		await using McpClient client = await McpClient.CreateAsync(
			new StdioClientTransport(new StdioClientTransportOptions
			{
				Command = "dotnet",
				Arguments = [typeof(SolutionHost).Assembly.Location, solutionPath],
			}),
			cancellationToken: CancellationToken);

		Assert.Equal(1, await CountTypesAsync(client, "FirstDraft"));
		Assert.Equal(0, await CountTypesAsync(client, "FinalDraft"));
		string references = await FindCatalogReferencesAsync(client);

		string generator = Path.Combine(folder, "Generators", "NameGenerator.cs");
		string source = await File.ReadAllTextAsync(generator, CancellationToken);

		// The new name is as long as the old one, so every location stays the same.
		await File.WriteAllTextAsync(generator, source.Replace("FirstDraft", "FinalDraft"), CancellationToken);

		// The server is still running, so this fails if it keeps the assembly locked.
		await FixtureSolutions.BuildAsync(Path.Combine(folder, "Generators", "Generators.csproj"), CancellationToken);

		using (JsonDocument overview = await CallAsync(client, "list_projects"))
		{
			Assert.Equal("Stale", overview.RootElement.GetProperty("freshness").GetString());
			Assert.Contains(
				"Generators/bin/Debug/netstandard2.0/Generators.dll",
				overview.RootElement.GetProperty("fileChanges").GetProperty("changes").EnumerateArray()
					.Select(static change => change.GetProperty("file").GetString()));
		}

		// Until the reload, the answers are still those of the loaded solution.
		Assert.Equal(1, await CountTypesAsync(client, "FirstDraft"));

		using (JsonDocument reloaded = await CallAsync(client, "reload_solution"))
		{
			Assert.Equal(0, reloaded.RootElement.GetProperty("loadProblems").GetArrayLength());
			Assert.False(reloaded.RootElement.TryGetProperty("freshness", out _));
		}

		Assert.Equal(1, await CountTypesAsync(client, "FinalDraft"));
		Assert.Equal(0, await CountTypesAsync(client, "FirstDraft"));

		// The base class that the generator writes as before is still the same type, and its uses follow what was renamed.
		Assert.Equal(references.Replace("FirstDraft", "FinalDraft"), await FindCatalogReferencesAsync(client));
	}

	private static async Task<JsonDocument> CallAsync(McpClient client, string tool, Dictionary<string, object?>? arguments = null)
	{
		CallToolResult result = await client.CallToolAsync(tool, arguments, cancellationToken: CancellationToken);
		string text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
		Assert.False(result.IsError ?? false, text);

		return JsonDocument.Parse(text);
	}

	private static async Task<int> CountTypesAsync(McpClient client, string name)
	{
		using JsonDocument types = await CallAsync(client, "find_types", new() { ["name"] = name });

		return types.RootElement.GetProperty("totalMatches").GetInt32();
	}

	private static async Task<string> FindCatalogReferencesAsync(McpClient client)
	{
		using JsonDocument references = await CallAsync(client, "find_references", new()
		{
			["symbolId"] = new
			{
				project = new { path = "App/App.csproj", targetFramework = "net11.0" },
				documentationId = "T:App.Catalog",
			},
		});
		Assert.NotEqual(0, references.RootElement.GetProperty("totalReferences").GetInt32());

		return references.RootElement.GetProperty("projects").GetRawText();
	}
}
