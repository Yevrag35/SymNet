using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using SymNet.Analysis;

namespace SymNet.Benchmarks.Serialization;

/// <summary>
/// Compares the JSON that every strategy writes and reads with that of the built-in converter.
/// </summary>
internal static class EquivalenceCheck
{
	private static readonly string[] s_inputs =
	[
		"\"Call\"", "\"call\"", "\"CALL\"", "\" Call \"", "\"C\\u0061ll\"", "\"Call,Read\"", "\"Call,\"", "\"Nothing\"", "\"\"",
		"1", "99", "-1", "1.5", "3000000000", "\"1\"", "\"+1\"", "\" 99 \"", "null", "true", "[]",
	];

	/// <summary>
	/// Compares every strategy with the built-in converter, and writes the results to the console.
	/// </summary>
	/// <returns>The number of results that mean something else, which doesn't include text that is only escaped differently.</returns>
	internal static int Run()
	{
		(string Name, Action<JsonSerializerOptions> Configure)[] variants =
		[
			("server options", static _ => { }),
			("indented", static options => options.WriteIndented = true),
			("default encoder", static options => options.Encoder = null),
			("camel case dictionary keys", static options => options.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase),
			("encoder that escapes Latin letters", static options => options.Encoder = JavaScriptEncoder.Create(UnicodeRanges.Cyrillic)),
		];

		int different = 0;
		foreach (WriteStrategy strategy in WriteStrategies.Candidates)
		{
			foreach ((string variant, Action<JsonSerializerOptions> configure) in variants)
			{
				different += Compare(strategy, variant, configure);
			}
		}

		return different;
	}

	/// <summary>
	/// Compares one strategy with the built-in converter for one set of options.
	/// </summary>
	/// <param name="strategy">The strategy.</param>
	/// <param name="variant">The description of the options.</param>
	/// <param name="configure">The change to make to the server's options.</param>
	/// <returns>The number of results that mean something else.</returns>
	private static int Compare(WriteStrategy strategy, string variant, Action<JsonSerializerOptions> configure)
	{
		JsonSerializerOptions expectedOptions = WriteStrategies.CreateOptions(WriteStrategy.BuiltIn);
		JsonSerializerOptions actualOptions = WriteStrategies.CreateOptions(strategy);
		configure(expectedOptions);
		configure(actualOptions);
		int identical = 0;
		int escaped = 0;
		int different = 0;
		foreach ((string what, Func<JsonSerializerOptions, string> convert) in GetConversions())
		{
			string expected = Try(convert, expectedOptions);
			string actual = Try(convert, actualOptions);
			if (expected == actual)
			{
				identical++;
			}
			else if (HasSameValue(expected, actual))
			{
				escaped++;
			}
			else
			{
				different++;
				Console.WriteLine($"  {what}: {Shorten(expected)} became {Shorten(actual)}");
			}
		}

		Console.WriteLine($"{strategy,-13} {variant,-35} {identical,4} identical, {escaped,3} only escaped differently, {different,3} different");

		return different;
	}

	/// <summary>
	/// Gets everything to compare.
	/// </summary>
	/// <returns>The conversions, each of which returns the JSON that it wrote or a description of the value that it read.</returns>
	private static IEnumerable<(string What, Func<JsonSerializerOptions, string> Convert)> GetConversions()
	{
		// The last name belongs to the highest value, so the one after it has none.
		foreach (ReferenceUsage usage in (ReferenceUsage[])[.. Enum.GetValues<ReferenceUsage>(), ReferenceUsage.Unknown + 1,
			(ReferenceUsage)(-1), (ReferenceUsage)int.MinValue, (ReferenceUsage)int.MaxValue])
		{
			yield return ($"value {usage}", options => JsonSerializer.Serialize(usage, options));
			yield return ($"array of {usage}", options => JsonSerializer.Serialize<ReferenceUsage[]>([usage, usage], options));
			yield return ($"nullable {usage}", options => JsonSerializer.Serialize<ReferenceUsage?>(usage, options));
			yield return ($"key {usage}", options => JsonSerializer.Serialize(
				new Dictionary<ReferenceUsage, int> { [usage] = 1 },
				options));
		}

		foreach (int references in (int[])[0, 5, 50, 1000])
		{
			ReferencesResult result = SampleResults.Create(references);
			yield return ($"result with {references} references", options => JsonSerializer.Serialize(
				result,
				WriteStrategies.GetToolResultTypeInfo(options)));
		}

		foreach (string json in s_inputs)
		{
			yield return ($"reading {json}", options => JsonSerializer.Deserialize<ReferenceUsage>(json, options).ToString());
			yield return ($"reading key {json}", options => string.Join(
				' ',
				JsonSerializer.Deserialize<Dictionary<ReferenceUsage, int>>($"{{{json}:1}}", options)!.Keys));
		}
	}

	/// <summary>
	/// Determines whether two JSON texts have the same value.
	/// </summary>
	/// <param name="expected">The first text.</param>
	/// <param name="actual">The second text.</param>
	/// <returns>
	/// <see langword="true"/> if both are valid and have the same value; otherwise, <see langword="false"/>.
	/// </returns>
	private static bool HasSameValue(string expected, string actual)
	{
		try
		{
			return JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(actual));
		}
		catch (JsonException)
		{
			return false;
		}
	}

	/// <summary>
	/// Shortens a text that is too long to show.
	/// </summary>
	/// <param name="text">The text.</param>
	/// <returns>The text on one line.</returns>
	private static string Shorten(string text)
	{
		string line = text.ReplaceLineEndings(@"\n");

		return line.Length > 80 ? $"{line[..80]}..." : line;
	}

	/// <summary>
	/// Runs a conversion.
	/// </summary>
	/// <param name="convert">The conversion.</param>
	/// <param name="options">The options to run it with.</param>
	/// <returns>The conversion's result, or the type of the exception that it threw.</returns>
	private static string Try(Func<JsonSerializerOptions, string> convert, JsonSerializerOptions options)
	{
		try
		{
			return convert(options);
		}
		catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
		{
			return exception.GetType().Name;
		}
	}
}
