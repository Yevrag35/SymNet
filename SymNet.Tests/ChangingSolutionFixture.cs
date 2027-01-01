using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.CodeAnalysis;
using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Represents a copy of the changing solution that is loaded once. Tests change its files, and then undo that.
/// </summary>
/// <remarks>
/// Loading never depends on the time that a file has, so each test starts with the same old time on every file and folder.
/// Whatever it writes has a later one then, however fast it does that.
/// </remarks>
public sealed class ChangingSolutionFixture : IAsyncLifetime
{
	private static readonly DateTime s_oldTime = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

	private readonly Dictionary<string, byte[]> _original = [];
	private string? _directory;
	private LoadedSolution? _loaded;

	internal LoadedSolution Loaded => _loaded ?? throw new InvalidOperationException("The fixture isn't initialized.");

	public async ValueTask InitializeAsync()
	{
		CancellationToken cancellationToken = TestContext.Current.CancellationToken;
		string solutionPath = await FixtureSolutions.CopyAsync(FixtureSolutions.Changing, "Changing", cancellationToken);
		_loaded = await LoadedSolution.LoadAsync(solutionPath, cancellationToken);
		_directory = Path.GetDirectoryName(solutionPath)!;
		foreach (string file in Directory.EnumerateFiles(_directory, "*", SearchOption.AllDirectories))
		{
			_original[file] = await File.ReadAllBytesAsync(file, cancellationToken);
		}
	}

	public ValueTask DisposeAsync()
	{
		_loaded?.Dispose();

		return ValueTask.CompletedTask;
	}

	internal string GetPath(string relativePath)
	{
		return Path.Combine(_directory!, relativePath);
	}

	/// <summary>
	/// Makes the files the same as they were when the solution was loaded.
	/// </summary>
	internal void Reset()
	{
		foreach (string file in Directory.EnumerateFiles(_directory!, "*", SearchOption.AllDirectories))
		{
			if (!_original.ContainsKey(file))
			{
				File.Delete(file);
			}
		}

		foreach ((string file, byte[] content) in _original)
		{
			_ = Directory.CreateDirectory(Path.GetDirectoryName(file)!);
			File.WriteAllBytes(file, content);
			File.SetCreationTimeUtc(file, s_oldTime);
			File.SetLastWriteTimeUtc(file, s_oldTime);
		}

		// The deepest ones come first, because removing one changes the time of the one that it is in.
		foreach (string folder in Directory.EnumerateDirectories(_directory!, "*", SearchOption.AllDirectories)
			.OrderByDescending(static folder => folder.Length))
		{
			if (!Directory.EnumerateFileSystemEntries(folder).Any())
			{
				Directory.Delete(folder);
			}
		}

		foreach (string folder in Directory.EnumerateDirectories(_directory!, "*", SearchOption.AllDirectories))
		{
			Directory.SetLastWriteTimeUtc(folder, s_oldTime);
		}
	}

	/// <summary>
	/// Remembers the current state of the files, as if the solution had just been loaded from them.
	/// </summary>
	internal SnapshotFiles Track(Solution? solution = null, DateTime? loadStartedAt = null, params string[] importedFiles)
	{
		solution ??= this.Loaded.Solution;

		return new SnapshotFiles(solution, solution, this.Loaded.FullPath, importedFiles, loadStartedAt ?? DateTime.UtcNow);
	}

	/// <summary>
	/// Allows or denies the current user to list a folder.
	/// </summary>
	internal static void SetListable(string folder, bool isListable)
	{
		if (!OperatingSystem.IsWindows())
		{
			File.SetUnixFileMode(
				folder,
				UnixFileMode.UserWrite | UnixFileMode.UserExecute | (isListable ? UnixFileMode.UserRead : UnixFileMode.None));

			return;
		}

		using WindowsIdentity user = WindowsIdentity.GetCurrent();
		DirectoryInfo directory = new(folder);
		DirectorySecurity security = directory.GetAccessControl();
		FileSystemAccessRule rule = new(user.User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
		if (isListable)
		{
			_ = security.RemoveAccessRule(rule);
		}
		else
		{
			security.AddAccessRule(rule);
		}

		directory.SetAccessControl(security);
	}
}
