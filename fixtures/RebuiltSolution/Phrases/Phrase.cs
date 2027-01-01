namespace Phrases;

public static class Phrase
{
	// Not a constant, because the compiler would copy its value into the assembly that uses it.
	public static string Text => "FirstPhrase";
}
