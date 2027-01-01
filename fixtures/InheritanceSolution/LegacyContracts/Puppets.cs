namespace Contracts;

// Only sees the older target framework of the project that declares the base class.
public class Puppet : Plugins.Stunt
{
	public override void Run(int times) => base.Run(times);

	public static void Play(Plugins.Trick trick) => trick.Run(3);
}

public class SharedPuppet : Shared
{
	public override void Work() => Create().Work();
}

public class SpoolUser
{
	public Plugins.Spool Use(Plugins.Spool spool) => spool[4..];
}
