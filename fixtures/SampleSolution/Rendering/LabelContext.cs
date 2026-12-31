using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Rendering;

// Two source generators that come with .NET write parts of this type, and one of them writes several files.
[JsonSerializable(typeof(Size))]
public sealed partial class LabelContext : JsonSerializerContext
{
	[GeneratedRegex("^[a-z]+$")]
	public static partial Regex LowerCase();
}
