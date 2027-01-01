using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Represents the tests that use the solutions with class and interface hierarchies, which are only loaded once for all of
/// them.
/// </summary>
[CollectionDefinition]
public sealed class InheritanceCollection : ICollectionFixture<InheritanceCollection.LoadedSolutions>
{
	/// <summary>
	/// Represents the solutions. One of them has its own source generators and is loaded twice, because Roslyn orders the
	/// generated files differently each time.
	/// </summary>
	public sealed class LoadedSolutions : IAsyncLifetime
	{
		private LoadedSolution? _generator;
		private LoadedSolution? _generatorAgain;
		private LoadedSolution? _inheritance;

		public LoadedSolution Generator => _generator ?? throw NotInitialized();

		public LoadedSolution GeneratorAgain => _generatorAgain ?? throw NotInitialized();

		public LoadedSolution Inheritance => _inheritance ?? throw NotInitialized();

		public async ValueTask InitializeAsync()
		{
			CancellationToken cancellationToken = TestContext.Current.CancellationToken;

			await Task.WhenAll(LoadGeneratorAsync(), LoadInheritanceAsync());

			async Task LoadGeneratorAsync()
			{
				await FixtureSolutions.BuildAsync(FixtureSolutions.Generator, cancellationToken);
				_generator = await LoadedSolution.LoadAsync(FixtureSolutions.Generator, cancellationToken);
				_generatorAgain = await LoadedSolution.LoadAsync(FixtureSolutions.Generator, cancellationToken);
			}

			async Task LoadInheritanceAsync()
			{
				await FixtureSolutions.RestoreAsync(FixtureSolutions.Inheritance, cancellationToken);
				_inheritance = await LoadedSolution.LoadAsync(FixtureSolutions.Inheritance, cancellationToken);
			}
		}

		public ValueTask DisposeAsync()
		{
			_generator?.Dispose();
			_generatorAgain?.Dispose();
			_inheritance?.Dispose();

			return ValueTask.CompletedTask;
		}

		private static InvalidOperationException NotInitialized()
		{
			return new InvalidOperationException("The fixture isn't initialized.");
		}
	}
}
