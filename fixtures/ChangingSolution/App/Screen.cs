using System.Text.RegularExpressions;
using Core;

namespace App;

public sealed partial class Screen
{
	public Engine Engine { get; } = new();

	// The other part only exists in memory, because a source generator writes it.
	[GeneratedRegex("^[0-9]+$")]
	public static partial Regex Digits();
}
