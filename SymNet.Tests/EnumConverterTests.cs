using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using SymNet.Analysis;
using SymNet.Generators;
using SymNet.Mcp;

namespace SymNet.Tests;

/// <summary>
/// Tests that generated converters do the same as the converter that comes with System.Text.Json, and that the serializer
/// uses them.
/// </summary>
public sealed class EnumConverterTests
{
	private static readonly (string Name, Action<JsonSerializerOptions> Configure)[] s_variants =
	[
		("no changes", static _ => { }),
		("default encoder", static options => options.Encoder = JavaScriptEncoder.Default),
		("relaxed encoder", static options => options.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping),
		("encoder for every character", static options => options.Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)),
		("encoder that escapes every letter", static options => options.Encoder = JavaScriptEncoder.Create(UnicodeRanges.Cyrillic)),
		("indented", static options => options.WriteIndented = true),
		("camel case keys", static options => options.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase),
	];

	[Theory]
	[InlineData("public enum Size { Small, Medium, Large }")]
	[InlineData("public enum Size { Medium = 5, Small = 4, Large = 9 }")]
	[InlineData("public enum Size { Small = -3, Medium = -1, Large = 2 }")]
	[InlineData("public enum Size { Small = int.MinValue, Large = int.MinValue + 2 }")]
	[InlineData("public enum Size { Small = int.MaxValue - 1, Large = int.MaxValue }")]
	[InlineData("public enum Size : byte { Small = 0, Large = 255 }")]
	[InlineData("public enum Size : sbyte { Small = -128, Large = 127 }")]
	[InlineData("public enum Size : short { Small = -2, Large = 1 }")]
	[InlineData("public enum Size : ushort { Small = 65000, Large = 65003 }")]
	[InlineData("public enum Size : uint { Small = uint.MaxValue - 2, Large = uint.MaxValue }")]
	[InlineData("public enum Size : long { Small = long.MinValue, Large = long.MinValue + 2 }")]
	[InlineData("public enum Size : long { Small = -1, Medium = 0, Large = 1 }")]
	[InlineData("public enum Size : ulong { Small = ulong.MaxValue - 2, Large = ulong.MaxValue }")]
	[InlineData("public enum Size { small, Small, @event }")]
	[InlineData("""public enum Size { [JsonStringEnumMemberName("!#$%()*,-. /09:;=?@AZ[]^_az{|}~")] A, [JsonStringEnumMemberName("")] B, C }""")]
	public void Generated_converter_does_the_same_as_the_built_in_one(string declaration)
	{
		GeneratorRun run = GeneratorRun.Create(declaration
			+ "[GenerateEnumConverter] public sealed partial class SizeConverter : JsonConverter<Size>;");

		Assert.Empty(run.GetProblems());
		CompareAll(run.Load(), "Size", "SizeConverter");
	}

	[Fact]
	public void Generated_converter_works_for_many_values_and_long_names()
	{
		string members = string.Join(", ", Enumerable.Range(0, 300)
			.Select(static i => $"[JsonStringEnumMemberName(\"{new string('x', 300)}{i}\")] V{i} = {i * 2}"));
		GeneratorRun run = GeneratorRun.Create($"public enum Size {{ {members} }}"
			+ "[GenerateEnumConverter] public sealed partial class SizeConverter : JsonConverter<Size>;");

		Assert.Contains("ReadOnlySpan<int> _starts", run.GetConverter());
		CompareAll(run.Load(), "Size", "SizeConverter");
	}

	[Fact]
	public void Generated_converter_can_have_any_name_and_convert_a_nested_enum()
	{
		GeneratorRun run = GeneratorRun.Create("""
			namespace @namespace.Inner;
			public static class Outer { public enum @enum { A, B } }
			[GenerateEnumConverter] public sealed partial class @class : JsonConverter<Outer.@enum>;
			""");

		Assert.Empty(run.GetProblems());
		CompareAll(run.Load(), "namespace.Inner.Outer+enum", "namespace.Inner.class");
	}

	[Fact]
	public void Usage_converter_does_the_same_as_the_built_in_one()
	{
		Compare<ReferenceUsage>(new ReferenceUsageConverter());
	}

	[Theory]
	[InlineData(0, false)]
	[InlineData(1, false)]
	[InlineData(2, false)]
	[InlineData(3, true)]
	[InlineData(4, true)]
	[InlineData(5, true)]
	public void Built_in_converter_is_only_created_when_names_cannot_be_copied(int variant, bool isCreated)
	{
		ReferenceUsageConverter converter = new();
		JsonSerializerOptions options = CreateOptions(converter, s_variants[variant].Configure);

		_ = JsonSerializer.Serialize(Enum.GetValues<ReferenceUsage>(), options);

		FieldInfo builtIn = typeof(ReferenceUsageConverter).GetField("_builtIn", BindingFlags.Instance | BindingFlags.NonPublic)!;
		Assert.Equal(isCreated, builtIn.GetValue(converter) is not null);
	}

	[Fact]
	public void Server_options_select_the_generated_converter_for_usages()
	{
		// The options also have a converter for every enum. The serializer creates the converter of a property's type even
		// if the property has one of its own, so this has to be the one for the type.
		Assert.Contains(SolutionTools.SerializerOptions.Converters, static converter => converter is JsonStringEnumConverter);
		Assert.IsType<ReferenceUsageConverter>(SolutionTools.SerializerOptions.GetTypeInfo(typeof(ReferenceUsage)).Converter);
	}

	[Fact]
	public void Source_generated_metadata_uses_generated_converters()
	{
		// The compiler generates this context and the converter of Weight from the same source. The one of ReferenceUsage
		// comes from another assembly.
		Parcel parcel = new(Weight.Heavy, ReferenceUsage.TypeCheck, Weight.Light);
		JsonSerializerOptions metadataOnly = new()
		{
			TypeInfoResolver = ParcelContext.Default,
			Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
		};

		Assert.IsType<WeightConverter>(ParcelContext.Default.Weight.Converter);
		Assert.IsType<ReferenceUsageConverter>(ParcelContext.Default.ReferenceUsage.Converter);
		foreach (string json in (string[])[
			JsonSerializer.Serialize(parcel, ParcelContext.Default.Parcel),
			JsonSerializer.Serialize(parcel, metadataOnly)])
		{
			Assert.Equal("""{"Weight":"Heavy","Usage":"TypeCheck","Optional":"Light"}""", json);
			Assert.Equal(parcel, JsonSerializer.Deserialize(json, ParcelContext.Default.Parcel));
		}
	}

	[Fact]
	public void Schemas_do_not_list_the_names_of_an_enum_with_a_generated_converter()
	{
		// If this fails, .NET can describe the converters of others. Then the documentation of the generator and of
		// ReferenceUsageConverter has to stop saying that it can't.
		Assert.Equal("true", GetSchema(new ReferenceUsageConverter()));
		Assert.Contains("\"TypeCheck\"", GetSchema(new JsonStringEnumConverter<ReferenceUsage>()));

		static string GetSchema(JsonConverter converter)
		{
			return CreateOptions(converter, static _ => { }).GetJsonSchemaAsNode(typeof(ReferenceUsage)).ToJsonString();
		}
	}

	private static void Compare<TEnum>(JsonConverter<TEnum> converter)
		where TEnum : struct, Enum
	{
		// All variants share the converter, because copies of serializer options do too.
		int compared = 0;
		foreach ((string name, Action<JsonSerializerOptions> configure) in s_variants)
		{
			JsonSerializerOptions expectedOptions = CreateOptions(new JsonStringEnumConverter<TEnum>(), configure);
			JsonSerializerOptions actualOptions = CreateOptions(converter, configure);
			foreach ((string what, Func<JsonSerializerOptions, string> convert) in GetConversions<TEnum>())
			{
				Assert.Equal($"{name}, {what}: {Try(convert, expectedOptions)}", $"{name}, {what}: {Try(convert, actualOptions)}");
				compared++;
			}
		}

		Assert.True(compared > 200, $"Only {compared} conversions were compared.");
	}

	private static void CompareAll(Assembly assembly, string enumName, string converterName)
	{
		_ = typeof(EnumConverterTests).GetMethod(nameof(Compare), BindingFlags.NonPublic | BindingFlags.Static)!
			.MakeGenericMethod(assembly.GetType(enumName, throwOnError: true)!)
			.Invoke(
				obj: null,
				BindingFlags.DoNotWrapExceptions,
				binder: null,
				[Activator.CreateInstance(assembly.GetType(converterName, throwOnError: true)!)],
				culture: null);
	}

	private static JsonSerializerOptions CreateOptions(JsonConverter converter, Action<JsonSerializerOptions> configure)
	{
		JsonSerializerOptions options = new(JsonSerializerOptions.Default) { Converters = { converter } };
		configure(options);

		return options;
	}

	private static IEnumerable<(string What, Func<JsonSerializerOptions, string> Convert)> GetConversions<TEnum>()
		where TEnum : struct, Enum
	{
		// The numbers next to a value are the ones that a wrong table would get wrong first.
		long[] numbers = [.. Enum.GetValues<TEnum>().Select(static value => unchecked((long)ToBits(value))), 0, 1000, long.MinValue, long.MaxValue];
		foreach (TEnum value in numbers
			.SelectMany(static number => (long[])[number, unchecked(number - 1), unchecked(number + 1)])
			.Select(static number => (TEnum)Enum.ToObject(typeof(TEnum), number))
			.Distinct())
		{
			yield return ($"value {value:D}", options => JsonSerializer.Serialize(value, options));
			yield return ($"array of {value:D}", options => JsonSerializer.Serialize<TEnum[]>([value, value], options));
			yield return ($"nullable {value:D}", options => JsonSerializer.Serialize<TEnum?>(value, options));
			yield return ($"key {value:D}", options => JsonSerializer.Serialize(new Dictionary<TEnum, TEnum> { [value] = value }, options));
			yield return ($"{value:D} with another writer", options => Write(value, options));
		}

		string name = JsonSerializer.Serialize(Enum.GetValues<TEnum>()[0], CreateOptions(new JsonStringEnumConverter<TEnum>(), static _ => { }))[1..^1];
		foreach (string json in (string[])[
			$"\"{name}\"", $"\"{name.ToUpperInvariant()}\"", $"\" {name} \"", $"\"{name},{name}\"", $"\"{name},\"", "\"Nothing\"", "\"\"",
			"0", "1", "-1", "1.5", "300", "99999999999", "\"1\"", "\"+1\"", "\" 99 \"", "null", "true", "[]"])
		{
			yield return ($"reading {json}", options => JsonSerializer.Deserialize<TEnum>(json, options).ToString("D"));
			yield return ($"reading key {json}", options => string.Join(
				' ',
				JsonSerializer.Deserialize<Dictionary<TEnum, int>>($"{{{json}:1}}", options)!.Keys.Select(static key => key.ToString("D"))));
		}
	}

	private static ulong ToBits<TEnum>(TEnum value)
		where TEnum : struct, Enum
	{
		return Enum.GetUnderlyingType(typeof(TEnum)) == typeof(ulong)
			? Convert.ToUInt64(value, CultureInfo.InvariantCulture)
			: unchecked((ulong)Convert.ToInt64(value, CultureInfo.InvariantCulture));
	}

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

	private static string Write<TEnum>(TEnum value, JsonSerializerOptions options)
		where TEnum : struct, Enum
	{
		using MemoryStream stream = new();
		using (Utf8JsonWriter writer = new(stream, new JsonWriterOptions
		{
			Encoder = JavaScriptEncoder.Create(UnicodeRanges.Cyrillic),
			Indented = !options.WriteIndented,
		}))
		{
			JsonSerializer.Serialize<TEnum[]>(writer, [value], options);
		}

		return Encoding.UTF8.GetString(stream.ToArray());
	}
}

internal sealed record Parcel(
	Weight Weight,
	[property: JsonConverter(typeof(ReferenceUsageConverter))] ReferenceUsage Usage,
	Weight? Optional);

[JsonSerializable(typeof(Parcel))]
internal sealed partial class ParcelContext : JsonSerializerContext;

[JsonConverter(typeof(WeightConverter))]
internal enum Weight
{
	Light,
	Heavy,
}

[GenerateEnumConverter]
internal sealed partial class WeightConverter : JsonConverter<Weight>;
