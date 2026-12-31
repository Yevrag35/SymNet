namespace Broken;

/// <summary>Only names a property of a bell with a character in it that can't be seen.</summary>
public class Invisible
{
	public void Check()
	{
		// The first name contains the character itself, and the second one an escape for it.
		var found = Missing.Finder.Find();
		found.Vol‍ume = 1;
		found.Vol\u200Dume = 2;
	}
}
