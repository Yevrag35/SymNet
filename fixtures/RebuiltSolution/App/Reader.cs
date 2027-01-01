using System.Text.RegularExpressions;

namespace App;

public sealed partial class Reader
{
	// A source generator of the solution writes this type.
	public Catalog? Current { get; set; }

	// A source generator of .NET writes the other part.
	[GeneratedRegex("^[0-9]+$")]
	public static partial Regex Digits();
}
