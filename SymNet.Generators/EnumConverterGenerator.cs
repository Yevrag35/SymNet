using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace SymNet.Generators;

/// <summary>
/// Generates the members of JSON converters for enums, with the names of the values as constant UTF-8 data.
/// </summary>
/// <remarks>
/// It extends a class that the user declares, instead of generating the whole class. The source generator of
/// System.Text.Json only sees the source that the user wrote, and rejects a converter that isn't in it.
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class EnumConverterGenerator : IIncrementalGenerator
{
	/// <summary>
	/// The complete name of the attribute that marks a converter.
	/// </summary>
	public const string AttributeName = "SymNet.Generators.GenerateEnumConverterAttribute";

	/// <summary>
	/// The name of the step that produces the converters to generate.
	/// </summary>
	public const string ConvertersStep = "Converters";

	/// <summary>
	/// The name of the step that produces the problems to report.
	/// </summary>
	public const string ProblemsStep = "Problems";

	private const string CATEGORY = "SymNet.Generators";

	/// <summary>
	/// The number of positions that a table can always have. A larger one has to be at least half full.
	/// </summary>
	private const int SMALL_TABLE = 256;

	private static readonly DiagnosticDescriptor s_invalidClass = new(
		"SYMNET001",
		"The class can't hold a generated converter",
		"'{0}' must be a partial class that derives from JsonConverter<T> for an enum, and can't be generic, nested, or local to its file",
		CATEGORY,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor s_flags = new(
		"SYMNET002",
		"The enum is a combination of flags",
		"'{0}' has the Flags attribute, so a value can have several names. Use JsonStringEnumConverter<{0}> for it.",
		CATEGORY,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor s_alias = new(
		"SYMNET003",
		"Two names of the enum have the same value",
		"'{0}.{1}' and '{0}.{2}' have the same value, and .NET doesn't define which name to write for it. Use JsonStringEnumConverter<{0}> for it.",
		CATEGORY,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor s_invalidRange = new(
		"SYMNET004",
		"The values of the enum can't be positions in a table",
		"'{0}' {1}. Use JsonStringEnumConverter<{0}> for it.",
		CATEGORY,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor s_invalidName = new(
		"SYMNET005",
		"A name of the enum can't be copied to JSON as it is",
		"The JSON name of '{0}.{1}' has a character that an encoder can escape, or starts or ends with a space. Use JsonStringEnumConverter<{0}> for it.",
		CATEGORY,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	private static readonly SymbolDisplayFormat s_identifier = new(
		miscellaneousOptions: SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

	private static readonly SymbolDisplayFormat s_namespace = SymbolDisplayFormat.FullyQualifiedFormat
		.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted);

	/// <inheritdoc/>
	public void Initialize(IncrementalGeneratorInitializationContext context)
	{
		context.RegisterPostInitializationOutput(static output =>
		{
			// An embedded attribute stays invisible to the projects that can see this project's internal types. Those can
			// use the generator as well, and would otherwise find the attribute twice.
			output.AddEmbeddedAttributeDefinition();
			output.AddSource("GenerateEnumConverterAttribute.g.cs", SourceText.From(EnumConverterSource.Attribute, Encoding.UTF8));
		});

		IncrementalValuesProvider<AnalyzedConverter> analyzed = context.SyntaxProvider.ForAttributeWithMetadataName(
			AttributeName,
			static (node, _) => node is ClassDeclarationSyntax,
			static (target, _) => Analyze(target));

		// The two outputs are separate because a problem has a position, which changes whenever the text above it does.
		IncrementalValuesProvider<EnumConverterModel> converters = analyzed
			.Where(static converter => converter.Model is not null)
			.Select(static (converter, _) => converter.Model!)
			.WithTrackingName(ConvertersStep);
		IncrementalValuesProvider<ConverterProblem> problems = analyzed
			.Where(static converter => converter.Problem is not null)
			.Select(static (converter, _) => converter.Problem!)
			.WithTrackingName(ProblemsStep);

		context.RegisterSourceOutput(converters, static (output, model) =>
			output.AddSource(model.FileName, SourceText.From(EnumConverterSource.Create(model), Encoding.UTF8)));
		context.RegisterSourceOutput(problems, static (output, problem) =>
			output.ReportDiagnostic(problem.ToDiagnostic()));
	}

	/// <summary>
	/// Finds out what to generate for a class with the attribute.
	/// </summary>
	/// <param name="target">The class.</param>
	/// <returns>The converter to generate, or the problem that prevents it.</returns>
	private static AnalyzedConverter Analyze(GeneratorAttributeSyntaxContext target)
	{
		ClassDeclarationSyntax declaration = (ClassDeclarationSyntax)target.TargetNode;
		INamedTypeSymbol converter = (INamedTypeSymbol)target.TargetSymbol;
		if (!declaration.Modifiers.Any(SyntaxKind.PartialKeyword)
			|| converter.IsGenericType
			|| converter.IsFileLocal
			|| converter.ContainingType is not null
			|| GetConvertedEnum(converter) is not { } enumType)
		{
			return Reject(s_invalidClass, converter.Name);
		}

		if (HasAttribute(enumType, "System.FlagsAttribute"))
		{
			return Reject(s_flags, enumType.Name);
		}

		bool isUnsigned = enumType.EnumUnderlyingType!.SpecialType
			is SpecialType.System_Byte or SpecialType.System_UInt16 or SpecialType.System_UInt32 or SpecialType.System_UInt64;
		Dictionary<ulong, IFieldSymbol> members = [];
		ulong lowest = 0;
		ulong highest = 0;
		foreach (ISymbol symbol in enumType.GetMembers())
		{
			if (symbol is not IFieldSymbol { HasConstantValue: true } member)
			{
				continue;
			}

			ulong bits = GetBits(member.ConstantValue!, isUnsigned);
			if (members.TryGetValue(bits, out IFieldSymbol? other))
			{
				return Reject(s_alias, enumType.Name, other.Name, member.Name);
			}

			if (members.Count == 0 || IsLower(bits, lowest, isUnsigned))
			{
				lowest = bits;
			}

			if (members.Count == 0 || IsLower(highest, bits, isUnsigned))
			{
				highest = bits;
			}

			members.Add(bits, member);
		}

		if (members.Count == 0)
		{
			return Reject(s_invalidRange, enumType.Name, "has no values");
		}

		// The distance is correct for negative values too, because the bits of the sign cancel out.
		ulong distance = unchecked(highest - lowest);
		if (distance >= (ulong)Math.Max(SMALL_TABLE, 2L * members.Count))
		{
			return Reject(
				s_invalidRange,
				enumType.Name,
				string.Format(CultureInfo.InvariantCulture, "has only {0} values, and they are too far apart for a table", members.Count));
		}

		string?[] names = new string?[(int)distance + 1];
		foreach (KeyValuePair<ulong, IFieldSymbol> member in members)
		{
			string? name = GetJsonName(member.Value);
			if (!CanCopy(name))
			{
				return Reject(s_invalidName, enumType.Name, member.Value.Name);
			}

			names[(int)unchecked(member.Key - lowest)] = name;
		}

		string? containingNamespace = converter.ContainingNamespace.IsGlobalNamespace
			? null
			: converter.ContainingNamespace.ToDisplayString(s_namespace);

		return new AnalyzedConverter(
			new EnumConverterModel(
				containingNamespace,
				converter.ToDisplayString(s_identifier),
				$"{converter.ToDisplayString(s_namespace).Replace("@", "")}.g.cs",
				enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
				enumType.EnumUnderlyingType.SpecialType is SpecialType.System_Int64 or SpecialType.System_UInt64,
				lowest,
				new EquatableArray<string?>(ImmutableArray.Create(names))),
			Problem: null);

		AnalyzedConverter Reject(DiagnosticDescriptor descriptor, params string[] arguments)
			=> new(Model: null, ConverterProblem.Create(descriptor, declaration.Identifier, arguments));
	}

	/// <summary>
	/// Determines whether a name is the same in JSON as it is outside of it, whichever of the two encoders that come with
	/// .NET writes it.
	/// </summary>
	/// <param name="name">The name.</param>
	/// <returns>
	/// <see langword="true"/> if it is, and the built-in converter accepts it; otherwise, <see langword="false"/>.
	/// </returns>
	private static bool CanCopy(string? name)
	{
		if (name is null || (name.Length > 0 && (name[0] == ' ' || name[name.Length - 1] == ' ')))
		{
			return false;
		}

		foreach (char character in name)
		{
			if (character is < ' ' or > '~' or '"' or '\\' or '&' or '\'' or '+' or '<' or '>' or '`')
			{
				return false;
			}
		}

		return true;
	}

	/// <summary>
	/// Gets the bits of a value.
	/// </summary>
	/// <param name="value">The value, in the enum's underlying type.</param>
	/// <param name="isUnsigned">Whether that type is unsigned.</param>
	/// <returns>The bits, with the sign extended to 64 bits.</returns>
	private static ulong GetBits(object value, bool isUnsigned)
	{
		return isUnsigned
			? Convert.ToUInt64(value, CultureInfo.InvariantCulture)
			: unchecked((ulong)Convert.ToInt64(value, CultureInfo.InvariantCulture));
	}

	/// <summary>
	/// Gets the enum that a class says it converts.
	/// </summary>
	/// <param name="converter">The class.</param>
	/// <returns>The enum, or <see langword="null"/> if the class doesn't directly derive from a converter for one.</returns>
	private static INamedTypeSymbol? GetConvertedEnum(INamedTypeSymbol converter)
	{
		return converter.BaseType is { MetadataName: "JsonConverter`1" } baseType
			&& baseType.ContainingNamespace.ToDisplayString() == "System.Text.Json.Serialization"
			&& baseType.TypeArguments[0] is INamedTypeSymbol { TypeKind: TypeKind.Enum } enumType
				? enumType
				: null;
	}

	/// <summary>
	/// Gets the name that a value has in JSON.
	/// </summary>
	/// <param name="member">The enum's member for the value.</param>
	/// <returns>The name, which is <see langword="null"/> only if an attribute says so.</returns>
	private static string? GetJsonName(IFieldSymbol member)
	{
		foreach (AttributeData attribute in member.GetAttributes())
		{
			if (attribute.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonStringEnumMemberNameAttribute"
				&& attribute.ConstructorArguments.Length == 1)
			{
				return attribute.ConstructorArguments[0].Value as string;
			}
		}

		return member.Name;
	}

	/// <summary>
	/// Determines whether a type has an attribute.
	/// </summary>
	/// <param name="type">The type.</param>
	/// <param name="attributeName">The attribute's complete name.</param>
	/// <returns><see langword="true"/> if it does; otherwise, <see langword="false"/>.</returns>
	private static bool HasAttribute(INamedTypeSymbol type, string attributeName)
	{
		foreach (AttributeData attribute in type.GetAttributes())
		{
			if (attribute.AttributeClass?.ToDisplayString() == attributeName)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Determines whether a value is lower than another one.
	/// </summary>
	/// <param name="left">The bits of the value.</param>
	/// <param name="right">The bits of the value to compare it with.</param>
	/// <param name="isUnsigned">Whether the values are unsigned.</param>
	/// <returns><see langword="true"/> if it is; otherwise, <see langword="false"/>.</returns>
	private static bool IsLower(ulong left, ulong right, bool isUnsigned)
	{
		return isUnsigned ? left < right : unchecked((long)left < (long)right);
	}
}
