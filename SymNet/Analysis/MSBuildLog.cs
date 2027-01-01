using System.Collections;
using Microsoft.Build.Framework;
using Microsoft.Build.Logging;
using Microsoft.CodeAnalysis;

namespace SymNet.Analysis;

/// <summary>
/// Represents the log that MSBuild writes while a solution loads, which tells its warnings and errors apart and names the
/// files that it imported.
/// </summary>
/// <remarks>
/// <para>
/// Roslyn reports each MSBuild warning as a failure, with the same wording as an error. The log keeps the severity that
/// MSBuild gave it. It has to be a binary log, because Roslyn ignores every other kind of logger.
/// </para>
/// <para>
/// The log is written to a temporary folder. It can contain environment variables, so dispose the instance as soon as
/// the solution has loaded, which deletes the folder.
/// </para>
/// </remarks>
public sealed class MSBuildLog : IDisposable
{
	private readonly DirectoryInfo _directory;
	private readonly List<BuildErrorEventArgs> _errors = [];
	private readonly HashSet<string> _importedFiles = new(StringComparer.OrdinalIgnoreCase);
	private readonly List<BuildWarningEventArgs> _warnings = [];

	/// <summary>
	/// Gets the files that MSBuild imported, except for those of SDKs and NuGet packages.
	/// </summary>
	/// <remarks>
	/// The log only has the imports of a project if another project refers to it, so some are usually missing.
	/// </remarks>
	/// <value>
	/// The full paths, or an empty collection if <see cref="Read"/> hasn't been called or couldn't read the log.
	/// </value>
	public IReadOnlyCollection<string> ImportedFiles => _importedFiles;

	/// <summary>
	/// Gets the logger to load the solution with.
	/// </summary>
	/// <value>The logger that writes the log.</value>
	public ILogger Logger { get; }

	/// <summary>
	/// Gets the warnings in the log.
	/// </summary>
	/// <value>The warnings, or an empty list if <see cref="Read"/> hasn't been called or couldn't read the log.</value>
	public IReadOnlyList<BuildWarningEventArgs> Warnings => _warnings;

	/// <summary>
	/// Initializes a new <see cref="MSBuildLog"/> instance with a temporary folder of its own.
	/// </summary>
	public MSBuildLog()
	{
		_directory = Directory.CreateTempSubdirectory("SymNet-");
		this.Logger = new BinaryLogger { Parameters = Path.Combine(_directory.FullName, "load.binlog") };
	}

	/// <summary>
	/// Deletes the log.
	/// </summary>
	public void Dispose()
	{
		try
		{
			_directory.Delete(recursive: true);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// A file that is still in use, such as by a virus scanner, is no reason to discard a loaded solution.
		}
	}

	/// <summary>
	/// Determines whether a diagnostic from Roslyn is only an MSBuild warning.
	/// </summary>
	/// <param name="diagnostic">The diagnostic.</param>
	/// <returns>
	/// <see langword="true"/> if the log has a matching warning and no matching error; otherwise,
	/// <see langword="false"/>, which includes every diagnostic that doesn't come from MSBuild.
	/// </returns>
	public bool IsWarning(WorkspaceDiagnostic diagnostic)
	{
		return _warnings.Exists(warning => Matches(diagnostic, warning.ProjectFile, warning.Message))
			&& !_errors.Exists(error => Matches(diagnostic, error.ProjectFile, error.Message));
	}

	/// <summary>
	/// Reads the warnings, errors, and imports that were logged.
	/// </summary>
	/// <remarks>
	/// Call this once, after the solution has loaded. If the log can't be read, this instance stays empty, so that
	/// <see cref="IsWarning"/> never plays down a diagnostic without proof.
	/// </remarks>
	/// <param name="cancellationToken">The token that cancels reading.</param>
	/// <exception cref="OperationCanceledException">Thrown when reading is canceled.</exception>
	public void Read(CancellationToken cancellationToken)
	{
		// The installed SDK can be newer than this reader, and its log can then contain parts that the reader doesn't know.
		// The reader skips those, but it refuses to read such a log at all unless something handles RecoverableReadError.
		BinaryLogReplayEventSource source = new() { AllowForwardCompatibility = true };
		source.RecoverableReadError += static _ => { };
		source.ErrorRaised += (_, error) => _errors.Add(error);
		source.WarningRaised += (_, warning) => _warnings.Add(warning);

		HashSet<string> toolFolders = new(StringComparer.OrdinalIgnoreCase);
		source.MessageRaised += (_, message) =>
		{
			if (message is ProjectImportedEventArgs { ImportIgnored: false, ImportedProjectFile: string path })
			{
				_ = _importedFiles.Add(path);
			}
		};
		source.StatusEventRaised += (_, status) =>
		{
			if (status is ProjectEvaluationFinishedEventArgs { Properties: IEnumerable properties })
			{
				AddToolFolders(properties, toolFolders);
			}
		};

		try
		{
			// Roslyn starts another process, with a log of its own, for projects that need a different kind of MSBuild.
			foreach (FileInfo file in _directory.EnumerateFiles("*.binlog"))
			{
				// Given only a path, Replay leaves the file open when it can't be read, and Dispose then can't delete it.
				using FileStream stream = file.OpenRead();
				using BinaryReader reader = BinaryLogReplayEventSource.OpenReader(stream);
				source.Replay(reader, cancellationToken);
			}
		}
		catch (Exception exception) when (exception
			is IOException
			or InvalidDataException
			or NotSupportedException
			or UnauthorizedAccessException)
		{
			_errors.Clear();
			_importedFiles.Clear();
			_warnings.Clear();
		}

		// The files of an SDK or a package never change. A new version has a folder of its own.
		_ = _importedFiles.RemoveWhere(path =>
		{
			foreach (string folder in toolFolders)
			{
				if (path.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}
			}

			return false;
		});
	}

	/// <summary>
	/// Finds the folders of the SDKs, of MSBuild, and of NuGet packages in the properties of a project.
	/// </summary>
	/// <param name="properties">The properties, as the log has them.</param>
	/// <param name="folders">The set to add the folders to.</param>
	private static void AddToolFolders(IEnumerable properties, HashSet<string> folders)
	{
		foreach (object? property in properties)
		{
			if (property is DictionaryEntry
				{
					Key: "MSBuildExtensionsPath" or "NetCoreRoot" or "NuGetPackageRoot",
					Value: string { Length: > 0 } folder,
				}
				&& Path.IsPathFullyQualified(folder))
			{
				_ = folders.Add(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar);
			}
		}
	}

	/// <summary>
	/// Determines whether a diagnostic from Roslyn describes an event in the log.
	/// </summary>
	/// <remarks>
	/// Roslyn puts the project's path and the event's message in a sentence of its own, which it translates. The message
	/// always comes last.
	/// </remarks>
	/// <param name="diagnostic">The diagnostic.</param>
	/// <param name="projectFile">The path of the project that the event belongs to, if it has one.</param>
	/// <param name="message">The event's message.</param>
	/// <returns>
	/// <see langword="true"/> if the diagnostic contains the project's path and ends with the message; otherwise,
	/// <see langword="false"/>.
	/// </returns>
	private static bool Matches(WorkspaceDiagnostic diagnostic, string? projectFile, string? message)
	{
		return !string.IsNullOrWhiteSpace(message)
			&& diagnostic.Message.EndsWith(message, StringComparison.Ordinal)
			&& diagnostic.Message.Contains(projectFile ?? string.Empty, StringComparison.Ordinal);
	}
}
