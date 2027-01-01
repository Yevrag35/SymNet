using Contracts;

namespace Plugins;

public interface IStartable
{
	void Start();
}

public class Trick : IAction
{
	public event EventHandler? Done
	{
		add { }
		remove { }
	}

	public int Cost => 2;

	public int this[int index] => index;

	public virtual void Run(int times)
	{
	}
}

public class Stunt : Trick
{
	public override void Run(int times) => base.Run(times);
}

public class Jog : Walk
{
	public override void Run(int times)
	{
#if NET11_0_OR_GREATER
		base.Run(times);
#endif
	}
}

// Starts things in both target frameworks, but only runs an action in the newer one.
public static class Stage
{
	public static void Open(IStartable startable, IAction action, Trick trick)
	{
		startable.Start();
		trick.Run(1);
#if NET11_0_OR_GREATER
		action.Run(1);
#endif
	}
}
