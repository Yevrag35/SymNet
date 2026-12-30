using System.Buffers.Binary;
using System.IO.Compression;
using Microsoft.Build.Framework;
using Microsoft.Build.Logging;
using Microsoft.CodeAnalysis;
using SymNet.Analysis;

namespace SymNet.Tests;

public sealed class MSBuildLogTests
{
	private const string PROJECT = "C:/Source/App.csproj";

	private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

	[Fact]
	public void Only_a_diagnostic_that_matches_a_warning_and_no_error_is_a_warning()
	{
		using MSBuildLog log = new();
		Write(log, Warning("Only a warning."), Warning("Both."), Error("Both."), Error("Only an error."));

		log.Read(CancellationToken);

		Assert.True(log.IsWarning(Diagnostic(PROJECT, "Only a warning.")));
		Assert.False(log.IsWarning(Diagnostic(PROJECT, "Both.")));
		Assert.False(log.IsWarning(Diagnostic(PROJECT, "Only an error.")));
		Assert.False(log.IsWarning(Diagnostic(PROJECT, "Not in the log.")));
		Assert.False(log.IsWarning(Diagnostic("C:/Source/Other.csproj", "Only a warning.")));
	}

	[Fact]
	public void A_log_in_a_newer_format_can_still_be_read()
	{
		using MSBuildLog log = new();
		Write(log, Warning("Only a warning."));
		SetFormatVersion(log.Logger.Parameters!, 999);

		log.Read(CancellationToken);

		Assert.True(log.IsWarning(Diagnostic(PROJECT, "Only a warning.")));
	}

	[Fact]
	public async Task A_log_that_can_not_be_read_proves_nothing_and_is_still_deleted()
	{
		using MSBuildLog log = new();
		string path = log.Logger.Parameters!;
		await File.WriteAllTextAsync(path, "This isn't a log.", CancellationToken);

		log.Read(CancellationToken);

		Assert.Empty(log.Warnings);
		Assert.False(log.IsWarning(Diagnostic(PROJECT, "Only a warning.")));

		log.Dispose();
		Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
	}

	private static WorkspaceDiagnostic Diagnostic(string project, string message)
	{
		return new WorkspaceDiagnostic(
			WorkspaceDiagnosticKind.Failure,
			$"Msbuild failed when processing the file '{project}' with message: {message}");
	}

	private static BuildErrorEventArgs Error(string message)
	{
		return new BuildErrorEventArgs(null, "TEST002", PROJECT, 1, 1, 0, 0, message, null, null) { ProjectFile = PROJECT };
	}

	private static BuildWarningEventArgs Warning(string message)
	{
		return new BuildWarningEventArgs(null, "TEST001", PROJECT, 1, 1, 0, 0, message, null, null) { ProjectFile = PROJECT };
	}

	// The unpacked log starts with the version of its format.
	private static void SetFormatVersion(string path, int version)
	{
		using MemoryStream content = new();
		using (GZipStream packed = new(File.OpenRead(path), CompressionMode.Decompress))
		{
			packed.CopyTo(content);
		}

		byte[] bytes = content.ToArray();
		BinaryPrimitives.WriteInt32LittleEndian(bytes, version);

		using GZipStream repacked = new(File.Create(path), CompressionLevel.Fastest);
		repacked.Write(bytes);
	}

	private static void Write(MSBuildLog log, params BuildEventArgs[] events)
	{
		EventArgsDispatcher source = new();
		log.Logger.Initialize(source);
		foreach (BuildEventArgs buildEvent in events)
		{
			source.Dispatch(buildEvent);
		}

		log.Logger.Shutdown();
	}
}
