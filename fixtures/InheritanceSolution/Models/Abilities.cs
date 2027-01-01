using Contracts;

namespace Models;

// Another file says what Magic and IntEffect are, so the names of the interfaces don't appear in this one.
public class Fireball : Magic
{
}

public class Inferno : Fireball
{
}

public interface IRitual : Magic
{
}

public class Summoning : IRitual
{
}

public struct Poison : IntEffect, IEffect<string>
{
}

public class BankVault : Vault
{
	public override void Tell()
	{
	}
}

// Two target frameworks of the other project declare these, and this project only sees the newer one.
public class Talisman : Plugins.ICharm
{
}

public class Medallion : Plugins.Amulet
{
}
