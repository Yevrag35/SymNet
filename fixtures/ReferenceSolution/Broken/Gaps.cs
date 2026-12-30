using Library;

namespace Broken;

/// <summary>Uses names that the compiler can't resolve. <c>Ring</c> isn't one of them here.</summary>
public class Gaps
{
	public void Check(Bell bell)
	{
		var found = Missing.Finder.Find();
		found.Ring();
		bell.Ring("loudly");

		dynamic late = bell;
		late.Ring();

		string text = "Ring";
#if Ring
		bell.Ring();
#endif
	}
}
