using Library;

namespace Broken;

/// <summary>Only names a property of a bell with escapes, not even here in any other way.</summary>
public class Escapes
{
	public void Check(Bell bell)
	{
		// This comment has Vol\u0075me in it.
		string text = "Vol\u0075me";
		var found = Missing.Finder.Find();
		found.Vol\u0075me = 1;
		found.\U00000056olume = 2;
		found.Vol\u0061me = 3;

		dynamic late = bell;
		late.Volum\u0065 = 4;
		bell.V\u006Flume = 5;
	}
}
