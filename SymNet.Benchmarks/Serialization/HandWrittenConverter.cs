using System.Text.Json;
using System.Text.Json.Serialization;
using SymNet.Analysis;

namespace SymNet.Benchmarks.Serialization;

/// <summary>
/// Provides what the hand-written converters for <see cref="ReferenceUsage"/> have in common, which is everything except
/// how they write a defined value.
/// </summary>
/// <remarks>
/// Reading, and using the enum as a dictionary key, go to the converter that <see cref="JsonStringEnumConverter{TEnum}"/>
/// creates. That keeps its rules for case, white space, numbers, and lists of names without repeating them.
/// </remarks>
internal abstract class HandWrittenConverter : JsonConverter<ReferenceUsage>
{
	private JsonConverter<ReferenceUsage>? _builtIn;

	/// <inheritdoc/>
	public override ReferenceUsage Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
	{
		return this.GetBuiltIn(options).Read(ref reader, typeToConvert, options);
	}

	/// <inheritdoc/>
	public override ReferenceUsage ReadAsPropertyName(
		ref Utf8JsonReader reader,
		Type typeToConvert,
		JsonSerializerOptions options)
	{
		return this.GetBuiltIn(options).ReadAsPropertyName(ref reader, typeToConvert, options);
	}

	/// <inheritdoc/>
	public override void WriteAsPropertyName(Utf8JsonWriter writer, ReferenceUsage value, JsonSerializerOptions options)
	{
		this.GetBuiltIn(options).WriteAsPropertyName(writer, value, options);
	}

	/// <summary>
	/// Writes a name that already has its quotes.
	/// </summary>
	/// <remarks>
	/// Raw values ignore the writer's indentation, so an indented writer gets the name without its quotes instead.
	/// </remarks>
	/// <param name="writer">The writer.</param>
	/// <param name="quotedName">The name in UTF-8, with the quotes around it and nothing in it that JSON has to escape.</param>
	protected static void WriteQuoted(Utf8JsonWriter writer, ReadOnlySpan<byte> quotedName)
	{
		if (writer.Options.Indented)
		{
			writer.WriteStringValue(quotedName[1..^1]);
		}
		else
		{
			writer.WriteRawValue(quotedName, skipInputValidation: true);
		}
	}

	/// <summary>
	/// Gets the built-in converter, which is only created when something needs it.
	/// </summary>
	/// <param name="options">The options to create it with.</param>
	/// <returns>The converter.</returns>
	private JsonConverter<ReferenceUsage> GetBuiltIn(JsonSerializerOptions options)
	{
		return _builtIn ??= CreateBuiltIn(options);
	}

	/// <summary>
	/// Creates the converter that System.Text.Json uses for the enum.
	/// </summary>
	/// <param name="options">The options to create it with.</param>
	/// <returns>The converter.</returns>
	internal static JsonConverter<ReferenceUsage> CreateBuiltIn(JsonSerializerOptions options)
	{
		return (JsonConverter<ReferenceUsage>)new JsonStringEnumConverter<ReferenceUsage>()
			.CreateConverter(typeof(ReferenceUsage), options)!;
	}
}

/// <summary>
/// Provides the converter that chooses a UTF-8 literal with a switch and lets the writer check it for characters to escape.
/// </summary>
internal sealed class Utf8SwitchConverter : HandWrittenConverter
{
	/// <inheritdoc/>
	public override void Write(Utf8JsonWriter writer, ReferenceUsage value, JsonSerializerOptions options)
	{
		ReadOnlySpan<byte> name;
		switch (value)
		{
			case ReferenceUsage.Other: name = "Other"u8; break;
			case ReferenceUsage.Call: name = "Call"u8; break;
			case ReferenceUsage.MethodGroup: name = "MethodGroup"u8; break;
			case ReferenceUsage.Read: name = "Read"u8; break;
			case ReferenceUsage.Write: name = "Write"u8; break;
			case ReferenceUsage.ReadWrite: name = "ReadWrite"u8; break;
			case ReferenceUsage.Subscribe: name = "Subscribe"u8; break;
			case ReferenceUsage.Unsubscribe: name = "Unsubscribe"u8; break;
			case ReferenceUsage.Create: name = "Create"u8; break;
			case ReferenceUsage.CreateArray: name = "CreateArray"u8; break;
			case ReferenceUsage.BaseType: name = "BaseType"u8; break;
			case ReferenceUsage.TypeArgument: name = "TypeArgument"u8; break;
			case ReferenceUsage.Constraint: name = "Constraint"u8; break;
			case ReferenceUsage.ParameterType: name = "ParameterType"u8; break;
			case ReferenceUsage.ReturnType: name = "ReturnType"u8; break;
			case ReferenceUsage.MemberType: name = "MemberType"u8; break;
			case ReferenceUsage.VariableType: name = "VariableType"u8; break;
			case ReferenceUsage.Cast: name = "Cast"u8; break;
			case ReferenceUsage.TypeCheck: name = "TypeCheck"u8; break;
			case ReferenceUsage.Catch: name = "Catch"u8; break;
			case ReferenceUsage.TypeOf: name = "TypeOf"u8; break;
			case ReferenceUsage.Attribute: name = "Attribute"u8; break;
			case ReferenceUsage.MemberAccess: name = "MemberAccess"u8; break;
			case ReferenceUsage.ExplicitImplementation: name = "ExplicitImplementation"u8; break;
			case ReferenceUsage.Using: name = "Using"u8; break;
			case ReferenceUsage.NameOf: name = "NameOf"u8; break;
			case ReferenceUsage.Documentation: name = "Documentation"u8; break;
			case ReferenceUsage.PatternDependency: name = "PatternDependency"u8; break;
			case ReferenceUsage.Unknown: name = "Unknown"u8; break;
			default:
				writer.WriteNumberValue((int)value);

				return;
		}

		writer.WriteStringValue(name);
	}
}

/// <summary>
/// Provides the converter that uses the value as an index into an array of names that are already encoded.
/// </summary>
internal sealed class EncodedTableConverter : HandWrittenConverter
{
	private static readonly JsonEncodedText[] s_names = CreateNames();

	/// <summary>
	/// Creates the names, in the order of the values.
	/// </summary>
	/// <returns>The names.</returns>
	internal static JsonEncodedText[] CreateNames()
	{
		return
		[
			JsonEncodedText.Encode("Other"u8),
			JsonEncodedText.Encode("Call"u8),
			JsonEncodedText.Encode("MethodGroup"u8),
			JsonEncodedText.Encode("Read"u8),
			JsonEncodedText.Encode("Write"u8),
			JsonEncodedText.Encode("ReadWrite"u8),
			JsonEncodedText.Encode("Subscribe"u8),
			JsonEncodedText.Encode("Unsubscribe"u8),
			JsonEncodedText.Encode("Create"u8),
			JsonEncodedText.Encode("CreateArray"u8),
			JsonEncodedText.Encode("BaseType"u8),
			JsonEncodedText.Encode("TypeArgument"u8),
			JsonEncodedText.Encode("Constraint"u8),
			JsonEncodedText.Encode("ParameterType"u8),
			JsonEncodedText.Encode("ReturnType"u8),
			JsonEncodedText.Encode("MemberType"u8),
			JsonEncodedText.Encode("VariableType"u8),
			JsonEncodedText.Encode("Cast"u8),
			JsonEncodedText.Encode("TypeCheck"u8),
			JsonEncodedText.Encode("Catch"u8),
			JsonEncodedText.Encode("TypeOf"u8),
			JsonEncodedText.Encode("Attribute"u8),
			JsonEncodedText.Encode("MemberAccess"u8),
			JsonEncodedText.Encode("ExplicitImplementation"u8),
			JsonEncodedText.Encode("Using"u8),
			JsonEncodedText.Encode("NameOf"u8),
			JsonEncodedText.Encode("Documentation"u8),
			JsonEncodedText.Encode("PatternDependency"u8),
			JsonEncodedText.Encode("Unknown"u8),
		];
	}

	/// <inheritdoc/>
	public override void Write(Utf8JsonWriter writer, ReferenceUsage value, JsonSerializerOptions options)
	{
		JsonEncodedText[] names = s_names;
		if ((uint)value < (uint)names.Length)
		{
			writer.WriteStringValue(names[(int)value]);
		}
		else
		{
			writer.WriteNumberValue((int)value);
		}
	}
}

/// <summary>
/// Provides the converter that chooses a UTF-8 literal with a switch and copies it to the output without checking it.
/// </summary>
internal sealed class RawSwitchConverter : HandWrittenConverter
{
	/// <inheritdoc/>
	public override void Write(Utf8JsonWriter writer, ReferenceUsage value, JsonSerializerOptions options)
	{
		ReadOnlySpan<byte> name;
		switch (value)
		{
			case ReferenceUsage.Other: name = "\"Other\""u8; break;
			case ReferenceUsage.Call: name = "\"Call\""u8; break;
			case ReferenceUsage.MethodGroup: name = "\"MethodGroup\""u8; break;
			case ReferenceUsage.Read: name = "\"Read\""u8; break;
			case ReferenceUsage.Write: name = "\"Write\""u8; break;
			case ReferenceUsage.ReadWrite: name = "\"ReadWrite\""u8; break;
			case ReferenceUsage.Subscribe: name = "\"Subscribe\""u8; break;
			case ReferenceUsage.Unsubscribe: name = "\"Unsubscribe\""u8; break;
			case ReferenceUsage.Create: name = "\"Create\""u8; break;
			case ReferenceUsage.CreateArray: name = "\"CreateArray\""u8; break;
			case ReferenceUsage.BaseType: name = "\"BaseType\""u8; break;
			case ReferenceUsage.TypeArgument: name = "\"TypeArgument\""u8; break;
			case ReferenceUsage.Constraint: name = "\"Constraint\""u8; break;
			case ReferenceUsage.ParameterType: name = "\"ParameterType\""u8; break;
			case ReferenceUsage.ReturnType: name = "\"ReturnType\""u8; break;
			case ReferenceUsage.MemberType: name = "\"MemberType\""u8; break;
			case ReferenceUsage.VariableType: name = "\"VariableType\""u8; break;
			case ReferenceUsage.Cast: name = "\"Cast\""u8; break;
			case ReferenceUsage.TypeCheck: name = "\"TypeCheck\""u8; break;
			case ReferenceUsage.Catch: name = "\"Catch\""u8; break;
			case ReferenceUsage.TypeOf: name = "\"TypeOf\""u8; break;
			case ReferenceUsage.Attribute: name = "\"Attribute\""u8; break;
			case ReferenceUsage.MemberAccess: name = "\"MemberAccess\""u8; break;
			case ReferenceUsage.ExplicitImplementation: name = "\"ExplicitImplementation\""u8; break;
			case ReferenceUsage.Using: name = "\"Using\""u8; break;
			case ReferenceUsage.NameOf: name = "\"NameOf\""u8; break;
			case ReferenceUsage.Documentation: name = "\"Documentation\""u8; break;
			case ReferenceUsage.PatternDependency: name = "\"PatternDependency\""u8; break;
			case ReferenceUsage.Unknown: name = "\"Unknown\""u8; break;
			default:
				writer.WriteNumberValue((int)value);

				return;
		}

		WriteQuoted(writer, name);
	}
}

/// <summary>
/// Provides the converter that finds each name in one block of constant data and copies it to the output without checking it.
/// </summary>
/// <remarks>
/// It needs no jump table, no initialization, and no objects, because the names and their positions are part of the
/// assembly.
/// </remarks>
internal sealed class RawBlobConverter : HandWrittenConverter
{
	private const int COUNT = 29;

	/// <summary>
	/// Gets the names with their quotes, in the order of the values.
	/// </summary>
	/// <value>The names in UTF-8.</value>
	private static ReadOnlySpan<byte> _names =>
		"\"Other\"\"Call\"\"MethodGroup\"\"Read\"\"Write\"\"ReadWrite\"\"Subscribe\"\"Unsubscribe\""u8
		+ "\"Create\"\"CreateArray\"\"BaseType\"\"TypeArgument\"\"Constraint\"\"ParameterType\"\"ReturnType\""u8
		+ "\"MemberType\"\"VariableType\"\"Cast\"\"TypeCheck\"\"Catch\"\"TypeOf\"\"Attribute\"\"MemberAccess\""u8
		+ "\"ExplicitImplementation\"\"Using\"\"NameOf\"\"Documentation\"\"PatternDependency\"\"Unknown\""u8;

	/// <summary>
	/// Gets the position of each name, followed by the position after the last one.
	/// </summary>
	/// <value>The positions in <see cref="_names"/>.</value>
	private static ReadOnlySpan<ushort> _starts =>
	[
		0, 7, 13, 26, 32, 39, 50, 61, 74, 82, 95, 105, 119, 131, 146, 158, 170, 184, 190, 201, 208, 216, 227, 241, 265, 272,
		280, 295, 314, 323,
	];

	/// <inheritdoc/>
	public override void Write(Utf8JsonWriter writer, ReferenceUsage value, JsonSerializerOptions options)
	{
		uint index = (uint)value;
		if (index < COUNT)
		{
			int start = _starts[(int)index];
			WriteQuoted(writer, _names[start.._starts[(int)index + 1]]);
		}
		else
		{
			writer.WriteNumberValue((int)value);
		}
	}
}

/// <summary>
/// Provides a converter that writes the same name for every value, to measure what the writer costs by itself.
/// </summary>
/// <remarks>
/// Its output is wrong for almost every value. It is the limit that a converter with an instant lookup would reach.
/// </remarks>
internal sealed class OneNameConverter : HandWrittenConverter
{
	private static readonly JsonEncodedText s_name = JsonEncodedText.Encode("Call"u8);

	/// <inheritdoc/>
	public override void Write(Utf8JsonWriter writer, ReferenceUsage value, JsonSerializerOptions options)
	{
		writer.WriteStringValue(s_name);
	}
}
