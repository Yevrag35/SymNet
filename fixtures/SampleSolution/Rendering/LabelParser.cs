using System.Text.RegularExpressions;

namespace Rendering;

// A source generator that comes with .NET writes the other part of this type, and several file-local types.
public static partial class LabelParser
{
	[GeneratedRegex("^[A-Z]+$")]
	public static partial Regex UpperCase();
}
