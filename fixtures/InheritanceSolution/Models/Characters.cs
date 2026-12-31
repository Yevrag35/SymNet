using Contracts;

namespace Models;

public class Arena
{
	public class Boss : Combatant
	{
		// Derives from the type around it.
		public sealed class SecondPhase : Boss
		{
		}
	}
}

// The other part names the base class.
public partial class Ranger
{
}

public sealed record Bow(int Damage) : Weapon(Damage);

// Has the same name as a class in another namespace.
public class Warrior : Combatant
{
}

public class Rogue : Player, IUnrelated
{
}

// Two target frameworks of the other project declare the base class, and this project only sees the newer one.
public class Cleric : Plugins.Healer
{
}
