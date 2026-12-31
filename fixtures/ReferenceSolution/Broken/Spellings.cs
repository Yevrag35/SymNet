namespace Broken;

/// <summary>Spells the name of a property that the compiler can't resolve in different ways.</summary>
public class Spellings
{
	/// <summary>Is like <see cref="Missing.Volume"/>, which is also <see cref="Missing.Vol&#117;me"/>.</summary>
	public void Check()
	{
		// Volume isn't used in this comment, and neither is it in the text below.
		string text = "Volume";
		var found = Missing.Finder.Find();
		found.Volume = 1;
		found.@Volume = 2;
		found.Vol\u0075me = 3;
		found.\U00000056ol\u0075me = 4;
		found.Vol\u200Dume = 5;
		found.VolumeLevel = 6;
		found.FullVolume = 7;
		_ = new { Volume = 8 };
	}
}
