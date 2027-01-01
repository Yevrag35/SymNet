using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using SymNet.Analysis;

namespace SymNet.Benchmarks.Serialization;

/// <summary>
/// Measures how long it takes to write one <see cref="ReferenceUsage"/>.
/// </summary>
[MemoryDiagnoser]
public class EnumWriteBenchmarks
{
	private const int VALUES = 16_384;
	private const int VALUES_PER_BUFFER = 64;

	private ArrayBufferWriter<byte> _buffer = null!;
	private JsonConverter<ReferenceUsage> _converter = null!;
	private JsonSerializerOptions _options = null!;
	private ReferenceUsage[] _usages = null!;
	private Utf8JsonWriter _writer = null!;

	/// <summary>
	/// Gets or sets how the values follow each other.
	/// </summary>
	/// <value>The pattern.</value>
	[ParamsAllValues]
	public UsagePattern Pattern { get; set; }

	/// <summary>
	/// Gets or sets how the values are written.
	/// </summary>
	/// <value>The strategy.</value>
	[ParamsAllValues]
	public WriteStrategy Strategy { get; set; }

	/// <summary>
	/// Creates everything that the measurement doesn't include.
	/// </summary>
	[GlobalSetup]
	public void SetUp()
	{
		_buffer = new ArrayBufferWriter<byte>(4096);
		_options = WriteStrategies.CreateOptions(this.Strategy);
		_converter = (JsonConverter<ReferenceUsage>)_options.GetConverter(typeof(ReferenceUsage));
		_usages = SampleResults.CreateUsages(this.Pattern, VALUES);
		_writer = new Utf8JsonWriter(_buffer, WriteStrategies.CreateWriterOptions(_options));
	}

	/// <summary>
	/// Writes many values. The output starts over every few values, so it always stays in the processor's fastest cache.
	/// </summary>
	/// <returns>The length of the last output.</returns>
	[Benchmark(OperationsPerInvoke = VALUES)]
	public int Write()
	{
		JsonConverter<ReferenceUsage> converter = _converter;
		JsonSerializerOptions options = _options;
		Utf8JsonWriter writer = _writer;
		ReadOnlySpan<ReferenceUsage> rest = _usages;
		int written = 0;
		while (!rest.IsEmpty)
		{
			_buffer.ResetWrittenCount();
			writer.Reset();
			writer.WriteStartArray();
			foreach (ReferenceUsage usage in rest[..VALUES_PER_BUFFER])
			{
				converter.Write(writer, usage, options);
			}

			writer.WriteEndArray();
			writer.Flush();
			written = _buffer.WrittenCount;
			rest = rest[VALUES_PER_BUFFER..];
		}

		return written;
	}
}

/// <summary>
/// Measures how long it takes to serialize the answer to a search for references.
/// </summary>
[MemoryDiagnoser]
public class ResultBenchmarks
{
	private ArrayBufferWriter<byte> _buffer = null!;
	private ReferencesResult _result = null!;
	private JsonTypeInfo<object> _typeInfo = null!;
	private Utf8JsonWriter _writer = null!;

	/// <summary>
	/// Gets or sets the number of references in the answer. A search returns up to 50 unless its caller asks for more.
	/// </summary>
	/// <value>The number of references.</value>
	[Params(5, 50, 1000)]
	public int References { get; set; }

	/// <summary>
	/// Gets or sets how the usage of each reference is written.
	/// </summary>
	/// <value>The strategy.</value>
	[Params(
		WriteStrategy.BuiltIn,
		WriteStrategy.Utf8Switch,
		WriteStrategy.EncodedTable,
		WriteStrategy.RawSwitch,
		WriteStrategy.RawBlob,
		WriteStrategy.Generated)]
	public WriteStrategy Strategy { get; set; }

	/// <summary>
	/// Creates everything that the measurement doesn't include.
	/// </summary>
	[GlobalSetup]
	public void SetUp()
	{
		JsonSerializerOptions options = WriteStrategies.CreateOptions(this.Strategy);
		_buffer = new ArrayBufferWriter<byte>(1 << 20);
		_result = SampleResults.Create(this.References);
		_typeInfo = WriteStrategies.GetToolResultTypeInfo(options);
		_writer = new Utf8JsonWriter(_buffer, WriteStrategies.CreateWriterOptions(options));
	}

	/// <summary>
	/// Serializes the answer to a string, which is what the MCP SDK does with it.
	/// </summary>
	/// <returns>The JSON.</returns>
	[Benchmark]
	public string ToText()
	{
		return JsonSerializer.Serialize(_result, _typeInfo);
	}

	/// <summary>
	/// Serializes the answer to a buffer that is used again every time, which leaves out the cost of creating a string.
	/// </summary>
	/// <returns>The length of the JSON.</returns>
	[Benchmark]
	public int ToUtf8()
	{
		_buffer.ResetWrittenCount();
		_writer.Reset();
		JsonSerializer.Serialize(_writer, _result, _typeInfo);

		return _buffer.WrittenCount;
	}
}

/// <summary>
/// Measures what it takes to create a converter and its lookup data once the code is compiled.
/// </summary>
[MemoryDiagnoser]
public class ConverterCreationBenchmarks
{
	private JsonSerializerOptions _options = null!;

	/// <summary>
	/// Creates the options, which every converter could share.
	/// </summary>
	[GlobalSetup]
	public void SetUp()
	{
		_options = WriteStrategies.CreateOptions(WriteStrategy.BuiltIn);
	}

	/// <summary>
	/// Creates the built-in converter, which fills three dictionaries.
	/// </summary>
	/// <returns>The converter.</returns>
	[Benchmark(Baseline = true)]
	public object BuiltIn()
	{
		return WriteStrategies.CreateConverter(WriteStrategy.BuiltIn, _options);
	}

	/// <summary>
	/// Creates the converter with a table, and the table itself, which normally happens only once.
	/// </summary>
	/// <returns>The converter and the table.</returns>
	[Benchmark]
	public (object Converter, object Names) EncodedTable()
	{
		return (new EncodedTableConverter(), EncodedTableConverter.CreateNames());
	}

	/// <summary>
	/// Creates a converter whose names are part of the assembly. This is the same for every strategy without a table.
	/// </summary>
	/// <returns>The converter.</returns>
	[Benchmark]
	public object RawBlob()
	{
		return new RawBlobConverter();
	}

	/// <summary>
	/// Creates the converter that the server uses.
	/// </summary>
	/// <returns>The converter.</returns>
	[Benchmark]
	public object Generated()
	{
		return new ReferenceUsageConverter();
	}
}

/// <summary>
/// Measures how long the first value takes in a new process, including the time to compile the code.
/// </summary>
/// <remarks>
/// The serializer has already written something without an enum by then, so its own startup isn't included.
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RunStrategy.ColdStart, launchCount: 25, warmupCount: 0, iterationCount: 1, invocationCount: 1)]
public class FirstWriteBenchmarks
{
	private JsonSerializerOptions _options = null!;
	private Utf8JsonWriter _writer = null!;

	/// <summary>
	/// Gets or sets how the value is written.
	/// </summary>
	/// <value>The strategy.</value>
	[Params(
		WriteStrategy.BuiltIn,
		WriteStrategy.Utf8Switch,
		WriteStrategy.EncodedTable,
		WriteStrategy.RawSwitch,
		WriteStrategy.RawBlob,
		WriteStrategy.Generated)]
	public WriteStrategy Strategy { get; set; }

	/// <summary>
	/// Creates the options and the writer, and uses both once.
	/// </summary>
	[GlobalSetup]
	public void SetUp()
	{
		_options = WriteStrategies.CreateOptions(WriteStrategy.BuiltIn);
		_writer = new Utf8JsonWriter(new ArrayBufferWriter<byte>(4096), WriteStrategies.CreateWriterOptions(_options));
		_writer.WriteStartArray();
		JsonSerializer.Serialize(_writer, new ProjectIdentity("Project.csproj", "net11.0"), _options);
	}

	/// <summary>
	/// Creates the converter and writes one value with it.
	/// </summary>
	[Benchmark]
	public void CreateAndWrite()
	{
		WriteStrategies.CreateConverter(this.Strategy, _options).Write(_writer, ReferenceUsage.Call, _options);
	}
}
