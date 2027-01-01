using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.MSBuild;
using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Tests which changes to the files of a solution are found, without loading it again for each of them.
/// </summary>
public sealed class SnapshotFilesTests : IClassFixture<ChangingSolutionFixture>
{
	private readonly ChangingSolutionFixture _solution;

	private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

	public SnapshotFilesTests(ChangingSolutionFixture solution)
	{
		_solution = solution;
		solution.Reset();
	}

	[Fact]
	public async Task Unchanged_files_are_never_reported()
	{
		SnapshotFiles files = _solution.Track();

		for (int i = 0; i < 3; i++)
		{
			Assert.Empty(await this.CheckAsync(files));
			Assert.Null(files.Freshness);
		}

		Assert.Empty(_solution.Loaded.Problems);
	}

	[Theory]
	[InlineData("App/App.csproj")]
	[InlineData("App/Screen.cs")]
	[InlineData("App.props")]
	[InlineData("ChangingSolution.slnx")]
	[InlineData("Core/obj/Debug/net11.0/Core.GlobalUsings.g.cs")]
	[InlineData("Core/obj/project.assets.json")]
	[InlineData("Core/Parts/Gear.cs")]
	[InlineData("Directory.Build.props")]
	[InlineData("Directory.Build.targets")]
	[InlineData("Directory.Packages.props")]
	[InlineData("Linked/Clock.cs")]
	public async Task Modifying_or_deleting_an_input_is_certain_and_reported_once(string file)
	{
		// The linked file belongs to three compilations, and so does everything that the two projects share.
		SnapshotFiles modified = _solution.Track();
		SnapshotFiles deleted = _solution.Track();

		await File.AppendAllTextAsync(_solution.GetPath(file), "\n", CancellationToken);
		Assert.Equal([new FileChange(file, FileChangeKind.Modified, IsPossible: false)], await this.CheckAsync(modified));
		Assert.Equal(Freshness.Stale, modified.Freshness);

		File.Delete(_solution.GetPath(file));
		Assert.Equal([new FileChange(file, FileChangeKind.Deleted, IsPossible: false)], await this.CheckAsync(deleted));
		Assert.Equal(Freshness.Stale, deleted.Freshness);
	}

	[Fact]
	public async Task Modifying_source_without_changing_its_length_is_noticed()
	{
		SnapshotFiles files = _solution.Track();
		string path = _solution.GetPath("Core/Engine.cs");
		string content = await File.ReadAllTextAsync(path, CancellationToken);

		await File.WriteAllTextAsync(path, content.Replace("10", "20"), CancellationToken);

		Assert.Equal([new FileChange("Core/Engine.cs", FileChangeKind.Modified, IsPossible: false)], await this.CheckAsync(files));
	}

	[Fact]
	public async Task Only_an_edit_that_keeps_both_the_length_and_the_time_goes_unnoticed()
	{
		SnapshotFiles files = _solution.Track();
		string path = _solution.GetPath("Core/Engine.cs");
		string content = await File.ReadAllTextAsync(path, CancellationToken);
		DateTime time = File.GetLastWriteTimeUtc(path);

		await File.WriteAllTextAsync(path, content.Replace("10", "20"), CancellationToken);
		File.SetLastWriteTimeUtc(path, time);
		Assert.Empty(await this.CheckAsync(files));

		await File.WriteAllTextAsync(path, content.Replace("10", "200"), CancellationToken);
		File.SetLastWriteTimeUtc(path, time);
		Assert.Single(await this.CheckAsync(files));
	}

	[Theory]
	[InlineData("App/App.csproj")]
	[InlineData("Core/Engine.cs")]
	[InlineData("Core/obj/project.assets.json")]
	public async Task Writing_the_same_content_again_is_not_a_change(string file)
	{
		SnapshotFiles files = _solution.Track();
		string path = _solution.GetPath(file);

		await File.WriteAllBytesAsync(path, await File.ReadAllBytesAsync(path, CancellationToken), CancellationToken);

		Assert.Empty(await this.CheckAsync(files));
		Assert.Null(files.Freshness);

		// The new time is remembered, and a real change after it is still found.
		await File.AppendAllTextAsync(path, "\n", CancellationToken);
		Assert.Single(await this.CheckAsync(files));
	}

	[Theory]
	[InlineData("App/Popup.cs")]
	[InlineData("Core/Excluded/Other.cs")]
	[InlineData("Core/New/Deep/Wheel.cs")]
	[InlineData("Linked/Calendar.cs")]
	public async Task A_new_source_file_is_only_a_possible_change(string file)
	{
		SnapshotFiles files = _solution.Track();
		string path = _solution.GetPath(file);

		_ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		await File.WriteAllTextAsync(path, "class New;", CancellationToken);

		Assert.Equal([new FileChange(file, FileChangeKind.Added, IsPossible: true)], await this.CheckAsync(files));
		Assert.Equal(Freshness.PossiblyStale, files.Freshness);

		// Something certain still has to be found afterwards.
		await File.AppendAllTextAsync(_solution.GetPath("Core/Engine.cs"), "\n", CancellationToken);
		Assert.Equal(["Core/Engine.cs", file], (await this.CheckAsync(files)).Select(static change => change.File));
		Assert.Equal(Freshness.Stale, files.Freshness);
	}

	[Theory]
	[InlineData("App/.cache/Hidden.cs")]
	[InlineData("App/bin/Debug/net11.0/Output.cs")]
	[InlineData("App/node_modules/package/Script.cs")]
	[InlineData("App/obj/Debug/net11.0/Generated.cs")]
	[InlineData("App/Readme.md")]
	[InlineData("Linked/Inner/Unrelated.cs")]
	[InlineData("Unrelated/Tool.cs")]
	public async Task A_new_file_that_no_project_includes_by_default_is_ignored(string file)
	{
		SnapshotFiles files = _solution.Track();
		string path = _solution.GetPath(file);

		_ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		await File.WriteAllTextAsync(path, "class New;", CancellationToken);

		Assert.Empty(await this.CheckAsync(files));
		Assert.Null(files.Freshness);
	}

	[Theory]
	[InlineData("App/Notes.txt")]
	[InlineData("Core/Excluded/Template.cs")]
	[InlineData("Core/obj/Debug/net11.0/Core.AssemblyInfo.cs")]
	public async Task A_file_that_no_result_depends_on_can_be_modified(string file)
	{
		SnapshotFiles files = _solution.Track();

		// No generator reads the notes, no project includes the template, and the third contains the current Git commit.
		await File.AppendAllTextAsync(_solution.GetPath(file), "\n", CancellationToken);

		Assert.Empty(await this.CheckAsync(files));
		Assert.Null(files.Freshness);
	}

	[Fact]
	public async Task An_additional_file_that_something_has_read_is_an_input()
	{
		Solution solution = _solution.Loaded.Solution;
		Project app = solution.Projects.Single(static project => project.Name == "App");

		// Each solution reads the file again, so this one doesn't affect the other tests.
		solution = solution
			.RemoveAdditionalDocument(app.AdditionalDocumentIds.Single())
			.AddAdditionalDocument(DocumentInfo.Create(
				DocumentId.CreateNewId(app.Id),
				"Notes.txt",
				loader: new FileTextLoader(_solution.GetPath("App/Notes.txt"), defaultEncoding: null),
				filePath: _solution.GetPath("App/Notes.txt")));
		_ = await solution.GetProject(app.Id)!.AdditionalDocuments.Single().GetTextAsync(CancellationToken);
		SnapshotFiles files = _solution.Track(solution);

		await File.AppendAllTextAsync(_solution.GetPath("App/Notes.txt"), "More.", CancellationToken);

		Assert.Equal([new FileChange("App/Notes.txt", FileChangeKind.Modified, IsPossible: false)], await this.CheckAsync(files));
	}

	[Fact]
	public async Task Renaming_source_is_a_certain_deletion_and_a_possible_addition()
	{
		SnapshotFiles file = _solution.Track();
		File.Move(_solution.GetPath("Core/Engine.cs"), _solution.GetPath("Core/Motor.cs"));
		Assert.Equal(
			[
				new FileChange("Core/Engine.cs", FileChangeKind.Deleted, IsPossible: false),
				new FileChange("Core/Motor.cs", FileChangeKind.Added, IsPossible: true),
			],
			await this.CheckAsync(file));

		SnapshotFiles folder = _solution.Track();
		Directory.Move(_solution.GetPath("Core/Parts"), _solution.GetPath("Core/Pieces"));
		Assert.Equal(
			[
				new FileChange("Core/Parts/Gear.cs", FileChangeKind.Deleted, IsPossible: false),
				new FileChange("Core/Pieces/Gear.cs", FileChangeKind.Added, IsPossible: true),
			],
			await this.CheckAsync(folder));
	}

	[Theory]
	[InlineData("App/Directory.Build.props")]
	[InlineData("Core/Directory.Packages.props")]
	[InlineData("global.json")]
	public async Task New_shared_configuration_is_a_possible_change(string file)
	{
		SnapshotFiles files = _solution.Track();

		await File.WriteAllTextAsync(_solution.GetPath(file), "<Project />", CancellationToken);

		Assert.Equal([new FileChange(file, FileChangeKind.Added, IsPossible: true)], await this.CheckAsync(files));
	}

	[Fact]
	public async Task Shared_configuration_above_the_nearest_one_only_matters_possibly_unless_it_is_imported()
	{
		string nearest = _solution.GetPath("App/Directory.Build.props");
		await File.WriteAllTextAsync(nearest, "<Project />", CancellationToken);

		// Core still uses the one that App no longer does.
		Solution onlyApp = _solution.Loaded.Solution;
		foreach (Project project in onlyApp.Projects.Where(static project => project.Name != "App").ToArray())
		{
			onlyApp = onlyApp.RemoveProject(project.Id);
		}

		SnapshotFiles unrelated = _solution.Track(onlyApp);
		await File.WriteAllTextAsync(nearest, """<Project><Import Project="..\Directory.Build.props" /></Project>""", CancellationToken);
		SnapshotFiles imported = _solution.Track(onlyApp);
		SnapshotFiles logged = _solution.Track(onlyApp, loadStartedAt: null, _solution.GetPath("Directory.Build.props"));
		await File.AppendAllTextAsync(_solution.GetPath("Directory.Build.props"), "\n", CancellationToken);

		FileChange change = new("Directory.Build.props", FileChangeKind.Modified, IsPossible: false);
		Assert.Contains(change with { IsPossible = true }, await this.CheckAsync(unrelated));
		Assert.Equal([change], await this.CheckAsync(imported));
		Assert.Equal([change], await this.CheckAsync(logged));
	}

	[Fact]
	public async Task Imports_that_only_the_log_of_MSBuild_shows_are_inputs()
	{
		// This uses what loading really found, which no other test may do because changes stay in it.
		await File.AppendAllTextAsync(_solution.GetPath("Core.props"), "\n", CancellationToken);
		await _solution.Loaded.CheckFilesAsync(findAll: true, CancellationToken);

		Assert.Contains(
			new FileChange("Core.props", FileChangeKind.Modified, IsPossible: false),
			_solution.Loaded.FileChanges!.Changes);
	}

	[Fact]
	public async Task Assemblies_in_the_folder_of_the_solution_are_inputs()
	{
		string generator = _solution.GetPath("Tools/Generator.dll");
		string library = _solution.GetPath("Tools/Library.dll");
		_ = Directory.CreateDirectory(Path.GetDirectoryName(library)!);
		File.Copy(typeof(SolutionHost).Assembly.Location, library);
		Solution solution = _solution.Loaded.Solution;
		ProjectId app = solution.Projects.Single(static project => project.Name == "App").Id;
		solution = solution
			.AddAnalyzerReference(app, new UnresolvedAnalyzerReference("../Tools/Generator.dll"))
			.AddMetadataReference(app, MetadataReference.CreateFromFile(library));
		SnapshotFiles files = _solution.Track(solution);

		// Building the solution creates a generator that it contains, and its source is missing until then.
		await File.WriteAllTextAsync(generator, "Built.", CancellationToken);
		await File.AppendAllTextAsync(library, "Built.", CancellationToken);

		Assert.Equal(
			[
				new FileChange("Tools/Generator.dll", FileChangeKind.Added, IsPossible: false),
				new FileChange("Tools/Library.dll", FileChangeKind.Modified, IsPossible: false),
			],
			await this.CheckAsync(files));
	}

	[Fact]
	public async Task A_change_stays_even_when_it_is_undone()
	{
		SnapshotFiles files = _solution.Track();
		string path = _solution.GetPath("Core/Engine.cs");
		string added = _solution.GetPath("Core/Temporary.cs");
		byte[] content = await File.ReadAllBytesAsync(path, CancellationToken);
		File.Delete(path);
		await File.WriteAllTextAsync(added, "class Temporary;", CancellationToken);
		FileChange[] changes = await this.CheckAsync(files);
		Assert.Equal(2, changes.Length);

		await File.WriteAllBytesAsync(path, content, CancellationToken);
		File.Delete(added);

		Assert.Equal(changes, await this.CheckAsync(files));
		Assert.Equal(Freshness.Stale, files.Freshness);

		// A new baseline knows nothing about them.
		Assert.Empty(await this.CheckAsync(_solution.Track()));
	}

	[Fact]
	public async Task Changes_while_MSBuild_was_reading_are_possible_ones()
	{
		DateTime loadStartedAt = DateTime.UtcNow.AddMinutes(-5);
		File.SetLastWriteTimeUtc(_solution.GetPath("App/App.csproj"), loadStartedAt.AddMinutes(1));
		File.SetLastWriteTimeUtc(_solution.GetPath("Core/Core.csproj"), DateTime.UtcNow.AddDays(1));
		await File.WriteAllTextAsync(_solution.GetPath("App/Late.cs"), "class Late;", CancellationToken);

		// Roslyn reads source after this, so when that was written makes no difference.
		File.SetLastWriteTimeUtc(_solution.GetPath("App/Screen.cs"), loadStartedAt.AddMinutes(1));

		SnapshotFiles files = _solution.Track(solution: null, loadStartedAt);

		FileChange[] expected =
		[
			new FileChange("App/App.csproj", FileChangeKind.Modified, IsPossible: true),
			new FileChange("App/Late.cs", FileChangeKind.Added, IsPossible: true),
		];
		Assert.Equal(expected, this.GetChanges(files));
		Assert.Equal(expected, await this.CheckAsync(files));
		Assert.Equal(Freshness.PossiblyStale, files.Freshness);

		// Later, the same file can change for certain.
		await File.AppendAllTextAsync(_solution.GetPath("App/App.csproj"), "\n", CancellationToken);
		Assert.Equal(expected[0] with { IsPossible = false }, (await this.CheckAsync(files))[0]);
	}

	[Fact]
	public async Task Opening_a_solution_does_not_read_its_source()
	{
		// If this no longer holds, a file can change after Roslyn reads it but before its state is remembered.
		using MSBuildWorkspace workspace = MSBuildWorkspace.Create();
		Solution opened = await workspace.OpenSolutionAsync(_solution.Loaded.FullPath, cancellationToken: CancellationToken);

		Assert.NotEmpty(opened.Projects);
		Assert.DoesNotContain(
			opened.Projects.SelectMany(static project => project.Documents),
			static document => document.TryGetTextVersion(out _));
	}

	[Fact]
	public async Task A_file_that_is_locked_while_it_changes_is_unverified_until_it_can_be_read()
	{
		SnapshotFiles files = _solution.Track();
		string path = _solution.GetPath("Core/Engine.cs");
		using (FileStream handle = new(path, FileMode.Append, FileAccess.Write, FileShare.None))
		{
			await handle.WriteAsync("\n"u8.ToArray(), CancellationToken);
			handle.Flush(flushToDisk: true);
			File.SetLastWriteTimeUtc(handle.SafeFileHandle, DateTime.UtcNow);

			Assert.Empty(await this.CheckAsync(files));
			Assert.Equal(Freshness.Unverified, files.Freshness);
			FileChanges changes = files.GetChanges(_solution.Loaded.GetRelativePath)!;
			Assert.Equal(1, changes.TotalUnverified);
			UnverifiedPath unverified = Assert.Single(changes.Unverified);
			Assert.Equal("Core/Engine.cs", unverified.Path);
			Assert.Contains("'Core/Engine.cs'", unverified.Reason);
			Assert.Contains("being used by another process", unverified.Reason);
		}

		Assert.Equal([new FileChange("Core/Engine.cs", FileChangeKind.Modified, IsPossible: false)], await this.CheckAsync(files));
		Assert.Equal(0, files.GetChanges(_solution.Loaded.GetRelativePath)!.TotalUnverified);
	}

	[Fact]
	public async Task A_folder_that_can_not_be_listed_is_unverified_until_it_can()
	{
		SnapshotFiles files = _solution.Track();
		string folder = _solution.GetPath("Core/Parts");
		await File.WriteAllTextAsync(Path.Combine(folder, "Cog.cs"), "class Cog;", CancellationToken);

		ChangingSolutionFixture.SetListable(folder, isListable: false);
		try
		{
			Assert.Empty(await this.CheckAsync(files));
			Assert.Equal(Freshness.Unverified, files.Freshness);
			Assert.Equal("Core/Parts", Assert.Single(files.GetChanges(_solution.Loaded.GetRelativePath)!.Unverified).Path);
		}
		finally
		{
			ChangingSolutionFixture.SetListable(folder, isListable: true);
		}

		Assert.Equal([new FileChange("Core/Parts/Cog.cs", FileChangeKind.Added, IsPossible: true)], await this.CheckAsync(files));
	}

	[Fact]
	public async Task Only_the_first_changes_are_listed_and_certain_ones_come_first()
	{
		SnapshotFiles files = _solution.Track();
		for (int i = 0; i < 30; i++)
		{
			await File.WriteAllTextAsync(_solution.GetPath($"App/A{i:00}.cs"), "class New;", CancellationToken);
		}

		await File.AppendAllTextAsync(_solution.GetPath("Linked/Clock.cs"), "\n", CancellationToken);
		FileChange[] listed = await this.CheckAsync(files);

		Assert.Equal(31, files.GetChanges(_solution.Loaded.GetRelativePath)!.TotalChanges);
		Assert.Equal(["Linked/Clock.cs", .. Enumerable.Range(0, 19).Select(static i => $"App/A{i:00}.cs")], listed.Select(static change => change.File));
	}

	[Fact]
	public async Task A_check_can_stop_at_the_first_certain_change_but_not_at_a_possible_one()
	{
		SnapshotFiles files = _solution.Track();
		await File.WriteAllTextAsync(_solution.GetPath("global.json"), "{}", CancellationToken);
		await File.WriteAllTextAsync(_solution.GetPath("App/Popup.cs"), "class New;", CancellationToken);

		await files.CheckAsync(findAll: false, CancellationToken);
		Assert.Equal(Freshness.PossiblyStale, files.Freshness);
		Assert.Equal(["App/Popup.cs", "global.json"], this.GetChanges(files).Select(static change => change.File));

		await File.AppendAllTextAsync(_solution.GetPath("App/Screen.cs"), "\n", CancellationToken);
		await File.AppendAllTextAsync(_solution.GetPath("Core/Engine.cs"), "\n", CancellationToken);
		await files.CheckAsync(findAll: false, CancellationToken);
		Assert.Equal(Freshness.Stale, files.Freshness);
		Assert.Single(this.GetChanges(files), static change => !change.IsPossible);

		await files.CheckAsync(findAll: true, CancellationToken);
		Assert.Equal(["App/Screen.cs", "Core/Engine.cs"], this.GetChanges(files).Where(static change => !change.IsPossible).Select(static change => change.File));
	}

	private async Task<FileChange[]> CheckAsync(SnapshotFiles files)
	{
		await files.CheckAsync(findAll: true, CancellationToken);

		return this.GetChanges(files);
	}

	private FileChange[] GetChanges(SnapshotFiles files)
	{
		return [.. files.GetChanges(_solution.Loaded.GetRelativePath)?.Changes ?? []];
	}
}
