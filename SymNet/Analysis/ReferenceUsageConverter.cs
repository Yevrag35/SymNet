using System.Text.Json.Serialization;
using SymNet.Generators;

namespace SymNet.Analysis;

/// <summary>
/// Provides the conversion of a <see cref="ReferenceUsage"/> to and from JSON, where it is its name.
/// </summary>
/// <remarks>
/// A JSON schema that is created from a type with a <see cref="ReferenceUsage"/> doesn't list the names, and allows any
/// value in their place. System.Text.Json only describes its own converters.
/// </remarks>
[GenerateEnumConverter]
public sealed partial class ReferenceUsageConverter : JsonConverter<ReferenceUsage>;
