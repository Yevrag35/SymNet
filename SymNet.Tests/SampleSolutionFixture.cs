using SymNet.Analysis;

[assembly: AssemblyFixture(typeof(SymNet.Tests.SampleSolutionFixture))]

namespace SymNet.Tests;

/// <summary>
/// Represents the sample solution, restored and loaded once for the whole test run.
/// </summary>
public sealed class SampleSolutionFixture : IAsyncLifetime
{
	private LoadedSolution? _loaded;

	public LoadedSolution Loaded => _loaded ?? throw new InvalidOperationException("The fixture isn't initialized.");

	public async ValueTask InitializeAsync()
	{
		await FixtureSolutions.RestoreAsync(FixtureSolutions.Sample, TestContext.Current.CancellationToken);
		_loaded = await LoadedSolution.LoadAsync(FixtureSolutions.Sample, TestContext.Current.CancellationToken);
	}

	public ValueTask DisposeAsync()
	{
		_loaded?.Dispose();

		return ValueTask.CompletedTask;
	}
}
