using Contracts;

namespace Plugins;

public class Healer : Player
{
}

public class Priest : Healer
{
}

#if NET11_0_OR_GREATER
public class Bard : Combatant
{
}
#endif

// Has another base class in each target framework.
public class Familiar :
#if NET11_0_OR_GREATER
	Combatant
#else
	Entity
#endif
{
}

public interface ICharm
{
}

public class Amulet : ICharm, IUnrelated
{
}
