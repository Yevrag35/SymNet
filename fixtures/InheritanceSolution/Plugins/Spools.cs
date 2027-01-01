namespace Plugins;

public class Spool
{
	public int Count => 10;

	public int this[int index] => index;

	public Spool Slice(int start, int length) => this;
}

public class SpoolUses
{
	public void Use(Spool spool, Range range)
	{
		_ = spool[range];
#if NET11_0_OR_GREATER
		_ = spool[3..];
		_ = spool[^3];
#endif
	}
}

// The name of this class isn't unique in the project.
file sealed class Clip
{
	public int Length => 10;

	public Clip Slice(int start, int length) => this[1..];
}
