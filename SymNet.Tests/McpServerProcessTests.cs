using System.Diagnostics;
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
		using Process server = StartServer(FixtureSolutions.Sample);
		server.ErrorDataReceived += static (_, _) => { };
		server.BeginErrorReadLine();

		await server.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""");
		await server.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
		await server.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"list_projects","arguments":{}}}""");

		bool answered = false;
		while (!answered)
		{
			string? line = await server.StandardOutput.ReadLineAsync(cancellationToken);
			Assert.NotNull(line);
			answered = ParseMessage(line).TryGetProperty("id", out JsonElement id) && id.GetInt32() == 2;
		}

		// Closing standard input is how a client ends the session, so the server has to exit without being killed.
		server.StandardInput.Close();
		string rest = await server.StandardOutput.ReadToEndAsync(cancellationToken);
		await server.WaitForExitAsync(cancellationToken);

		Assert.All(rest.Split('\n', StringSplitOptions.RemoveEmptyEntries), static line => ParseMessage(line));
		Assert.Equal(0, server.ExitCode);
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

	private static JsonElement ParseMessage(string line)
	{
		using JsonDocument message = JsonDocument.Parse(line);
		Assert.Equal("2.0", message.RootElement.GetProperty("jsonrpc").GetString());

		return message.RootElement.Clone();
	}

	private static Process StartServer(params string[] arguments)
	{
		return Process.Start(new ProcessStartInfo("dotnet", [typeof(SolutionHost).Assembly.Location, .. arguments])
		{
			RedirectStandardError = true,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
		})!;
	}
}
