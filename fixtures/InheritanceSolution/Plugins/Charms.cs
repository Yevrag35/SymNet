using Contracts;

namespace Plugins;

public interface ICharm
{
}

public class Amulet : ICharm, IUnrelated
{
}

// Implements another interface in each target framework.
public class Scroll :
#if NET11_0_OR_GREATER
	ISpell
#else
	IAbility
#endif
{
}

// Another file declares a class with the same name.
file sealed class Clip
{
	public int Length => 10;

	public Clip Slice(int start, int length) => this[2..];
}
