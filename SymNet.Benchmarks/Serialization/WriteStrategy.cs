using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using SymNet.Analysis;
using SymNet.Mcp;

namespace SymNet.Benchmarks.Serialization;

/// <summary>
/// Represents a way to write a <see cref="ReferenceUsage"/> as JSON.
/// </summary>
public enum WriteStrategy
{
	/// <summary>
	/// The converter that System.Text.Json provides, which looks the name up in a dictionary.
	/// </summary>
	BuiltIn,

	/// <summary>
	/// A switch that returns UTF-8 literals, which the writer checks for characters to escape.
	/// </summary>
	Utf8Switch,

	/// <summary>
	/// An array of names that are already encoded, with the value as the index.
	/// </summary>
	EncodedTable,

	/// <summary>
	/// A switch that returns UTF-8 literals with quotes, which the writer copies without checking them.
	/// </summary>
	RawSwitch,

	/// <summary>
	/// One block of constant data with all names and their quotes, which the writer copies from without checking it.
	/// </summary>
	RawBlob,

	/// <summary>
	/// The converter that the source generator creates and the server uses, which works like <see cref="RawBlob"/> but also
	/// checks the encoder.
	/// </summary>
	Generated,

	/// <summary>
	/// The same name for every value, which shows what the writer costs without a lookup. Its output isn't correct.
	/// </summary>
	OneName,
}

/// <summary>
/// Provides the converters and serializer options of each <see cref="WriteStrategy"/>.
/// </summary>
internal static class WriteStrategies
{
	/// <summary>
	/// The strategies whose output is supposed to be the same as that of <see cref="WriteStrategy.BuiltIn"/>.
	/// </summary>
	internal static readonly WriteStrategy[] Candidates =
	[
		WriteStrategy.Utf8Switch,
		WriteStrategy.EncodedTable,
		WriteStrategy.RawSwitch,
		WriteStrategy.RawBlob,
		WriteStrategy.Generated,
	];

	/// <summary>
	/// Creates the converter of a strategy.
	/// </summary>
	/// <param name="strategy">The strategy.</param>
	/// <param name="options">The options that the built-in converter reads its encoder from.</param>
	/// <returns>The converter.</returns>
	/// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="strategy"/> isn't defined.</exception>
	internal static JsonConverter<ReferenceUsage> CreateConverter(WriteStrategy strategy, JsonSerializerOptions options)
	{
		return strategy switch
		{
			WriteStrategy.BuiltIn => HandWrittenConverter.CreateBuiltIn(options),
			WriteStrategy.Utf8Switch => new Utf8SwitchConverter(),
			WriteStrategy.EncodedTable => new EncodedTableConverter(),
			WriteStrategy.RawSwitch => new RawSwitchConverter(),
			WriteStrategy.RawBlob => new RawBlobConverter(),
			WriteStrategy.Generated => new ReferenceUsageConverter(),
			WriteStrategy.OneName => new OneNameConverter(),
			_ => throw new ArgumentOutOfRangeException(nameof(strategy), strategy, message: null),
		};
	}

	/// <summary>
	/// Creates the server's serializer options with the converter of a strategy.
	/// </summary>
	/// <param name="strategy">The strategy.</param>
	/// <returns>The options, which for <see cref="WriteStrategy.Generated"/> are the same as the server's.</returns>
	internal static JsonSerializerOptions CreateOptions(WriteStrategy strategy)
	{
		JsonSerializerOptions options = new(SolutionTools.SerializerOptions);
		if (strategy == WriteStrategy.BuiltIn)
		{
			// The built-in converter keeps the encoder, which a caller can still change, so the options have to create it.
			options.Converters.Insert(0, new JsonStringEnumConverter<ReferenceUsage>());
		}
		else if (strategy != WriteStrategy.Generated)
		{
			// The first converter that fits is used, so this replaces the one that the server's options already have.
			options.Converters.Insert(0, CreateConverter(strategy, options));
		}

		return options;
	}

	/// <summary>
	/// Creates the writer settings that <see cref="JsonSerializer"/> uses when it creates a writer for some options.
	/// </summary>
	/// <param name="options">The serializer options.</param>
	/// <returns>The writer settings.</returns>
	internal static JsonWriterOptions CreateWriterOptions(JsonSerializerOptions options)
	{
		return new JsonWriterOptions
		{
			Encoder = options.Encoder,
			Indented = options.WriteIndented,
			SkipValidation = true,
		};
	}

	/// <summary>
	/// Gets the metadata that the MCP SDK serializes a tool's result with.
	/// </summary>
	/// <param name="options">The options that the tool is registered with.</param>
	/// <returns>The metadata for <see cref="object"/>, which makes the serializer look at the result's own type.</returns>
	internal static JsonTypeInfo<object> GetToolResultTypeInfo(JsonSerializerOptions options)
	{
		return (JsonTypeInfo<object>)options.GetTypeInfo(typeof(object));
	}
}
