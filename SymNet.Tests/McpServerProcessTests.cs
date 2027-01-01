using System.Text.Json;
using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Tests the server as a process: its arguments, its exit code, and what it writes to standard output.
/// </summary>
public sealed class McpServerProcessTests
{
	// The unused parameter makes sure that the sample solution is restored before a server loads it.
	public McpServerProcessTests(SampleSolutionFixture _)
	{
	}

	[Fact]
	public async Task Standard_output_carries_only_protocol_messages()
	{
		CancellationToken cancellationToken = TestContext.Current.CancellationToken;
		using Process server = StartServer([FixtureSolutions.Sample]);

		_ = await CallAsync(server, """{"name":"list_projects","arguments":{}}""");

		// Closing standard input is how a client ends the session, so the server has to exit without being killed.
		server.StandardInput.Close();
		string rest = await server.StandardOutput.ReadToEndAsync(cancellationToken);
		await server.WaitForExitAsync(cancellationToken);

		Assert.All(rest.Split('\n', StringSplitOptions.RemoveEmptyEntries), static line => ParseMessage(line));
		Assert.Equal(0, server.ExitCode);
	}

	[Fact]
	public async Task Usage_of_a_reference_is_written_by_the_generated_converter()
	{
		// The built-in converter writes the same JSON, so only the code that ran can tell them apart. The runtime adds a
		// line to this file for every method that it compiles, which it does when something calls the method.
		string methods = Path.Combine(AppContext.BaseDirectory, "MethodsOfServer.txt");
		File.Delete(methods);
		using Process server = StartServer(
			[FixtureSolutions.Sample],
			("DOTNET_JitDisasmSummary", "1"),
			("DOTNET_JitStdOutFile", methods));

		JsonElement result = await CallAsync(server, """
			{"name":"find_references","arguments":{"symbolId":{"project":{"path":"Rendering/Rendering.csproj",
			"targetFramework":"net11.0"},"documentationId":"P:Rendering.Gauge.Level"}}}
			""".ReplaceLineEndings(""));
		server.StandardInput.Close();
		await server.WaitForExitAsync(TestContext.Current.CancellationToken);
		string compiled = await File.ReadAllTextAsync(methods, TestContext.Current.CancellationToken);

		Assert.Contains("\"usage\":\"Read\"", result.GetProperty("content")[0].GetProperty("text").GetString());
		Assert.Contains($"{typeof(ReferenceUsageConverter).FullName}:Write(", compiled);
		Assert.DoesNotContain($"{typeof(ReferenceUsageConverter).FullName}:GetBuiltIn(", compiled);
	}

	[Theory]
	[InlineData]
	[InlineData("DoesNotExist.slnx")]
	[InlineData("One.slnx", "Two.slnx")]
	public async Task Server_rejects_invalid_arguments_without_writing_to_standard_output(params string[] arguments)
	{
		using Process server = StartServer(arguments);

		string output = await server.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
		string error = await server.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
		await server.WaitForExitAsync(TestContext.Current.CancellationToken);

		Assert.Equal(1, server.ExitCode);
		Assert.Empty(output);
		Assert.NotEmpty(error);
	}

	private static async Task<JsonElement> CallAsync(Process server, string call)
	{
		server.ErrorDataReceived += static (_, _) => { };
		server.BeginErrorReadLine();

		await server.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""");
		await server.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
		await server.StandardInput.WriteLineAsync($$"""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{{call}}}""");

		while (true)
		{
			string? line = await server.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken);
			Assert.NotNull(line);
			JsonElement message = ParseMessage(line);
			if (message.TryGetProperty("id", out JsonElement id) && id.GetInt32() == 2)
			{
				return message.GetProperty("result");
			}
		}
	}

	private static JsonElement ParseMessage(string line)
	{
		using JsonDocument message = JsonDocument.Parse(line);
		Assert.Equal("2.0", message.RootElement.GetProperty("jsonrpc").GetString());

		return message.RootElement.Clone();
	}

	private static Process StartServer(string[] arguments, params (string Name, string Value)[] environment)
	{
		ProcessStartInfo startInfo = new("dotnet", [typeof(SolutionHost).Assembly.Location, .. arguments])
		{
			RedirectStandardError = true,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
		};

		foreach ((string name, string value) in environment)
		{
			startInfo.Environment[name] = value;
		}

		return Process.Start(startInfo)!;
	}
}
