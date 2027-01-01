extern alias Legacy;

using Contracts;

namespace Models;

// A file with global aliases and the project file say what Cog, Stamp, and Measure are.
[Stamp(3)]
public class AliasedUses
{
	private readonly Cog _cog = new(5);

	public int Use(Cog other)
	{
		_ = new Cog.Tooth();
		_ = new Cog() + other;

		return Measure(_cog);
	}

	public void Extend(IntStore store)
	{
		store.KeepTwice(1);
		StoreExtensions.KeepTwice(store, 2);
	}

	// Two projects compile the file that declares these.
	public void Share()
	{
		Shared.Create().Work();
		Legacy::Contracts.Shared.Create().Work();
	}
}

public class SharedModel : Shared
{
	public override void Work()
	{
	}
}

public class LegacySharedModel : Legacy::Contracts.Shared
{
	public override void Work()
	{
	}
}
