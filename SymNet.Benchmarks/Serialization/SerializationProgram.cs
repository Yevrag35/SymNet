using BenchmarkDotNet.Running;

namespace SymNet.Benchmarks.Serialization;

/// <summary>
/// Runs the measurements of how results are converted to JSON.
/// </summary>
internal static class SerializationProgram
{
	/// <summary>
	/// Runs what the arguments ask for.
	/// </summary>
	/// <param name="args">The arguments after <c>serialization</c>.</param>
	/// <returns>The exit code, which is zero if everything ran and every strategy means the same.</returns>
	internal static int Run(string[] args)
	{
		if (args is ["check"])
		{
			return EquivalenceCheck.Run() == 0 ? 0 : 1;
		}

		if (args is ["loop", string name] && Enum.TryParse(name, ignoreCase: true, out WriteStrategy strategy))
		{
			Loop(strategy);

			return 0;
		}

		_ = BenchmarkSwitcher.FromTypes(
		[
			typeof(EnumWriteBenchmarks),
			typeof(ResultBenchmarks),
			typeof(ConverterCreationBenchmarks),
			typeof(FirstWriteBenchmarks),
		]).Run(args);

		return 0;
	}

	/// <summary>
	/// Serializes with one strategy for long enough that the runtime compiles the code with all optimizations.
	/// </summary>
	/// <remarks>
	/// It is for looking at that code, which the runtime writes to a file when <c>DOTNET_JitDisasm</c> and
	/// <c>DOTNET_JitStdOutFile</c> are set.
	/// </remarks>
	/// <param name="strategy">The strategy.</param>
	private static void Loop(WriteStrategy strategy)
	{
		EnumWriteBenchmarks values = new() { Pattern = UsagePattern.Typical, Strategy = strategy };
		ResultBenchmarks results = new() { References = 50, Strategy = strategy };
		values.SetUp();
		results.SetUp();
		Stopwatch clock = Stopwatch.StartNew();
		long written = 0;
		while (clock.Elapsed.TotalSeconds < 4)
		{
			written += values.Write() + results.ToUtf8();
		}

		Console.WriteLine($"{strategy}: {written} bytes");
	}
}
