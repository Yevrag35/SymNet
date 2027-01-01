namespace Contracts;

// Two projects compile this file, and each of them gets types and members of its own.
public class Shared
{
	public virtual void Work()
	{
	}

	public static Shared Create() => new();
}
