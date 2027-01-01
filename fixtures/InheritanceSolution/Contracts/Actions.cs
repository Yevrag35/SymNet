namespace Contracts;

public interface IAction
{
	event EventHandler? Done;

	int Cost { get; }

	int this[int index] { get; }

	void Run(int times);

	// Has an implementation of its own, so a class doesn't need one.
	void Stop()
	{
	}
}

// Implements a member of the interface that it extends.
public interface IQuickAction : IAction
{
	void IAction.Run(int times)
	{
	}
}

public abstract class ActionBase : IAction
{
	public virtual event EventHandler? Done;

	public virtual int Cost => 1;

	public virtual int this[int index] => index;

	public abstract void Run(int times);

	// Has the same name, but doesn't implement or override anything.
	public void Run()
	{
		this.Run(1);
		this.Done?.Invoke(this, EventArgs.Empty);
	}
}

public class Walk : ActionBase
{
	public override void Run(int times)
	{
	}
}

public sealed class Sprint : Walk
{
	public override int Cost => base.Cost + 1;

	public sealed override void Run(int times) => base.Run(times);
}

public interface IReceiver<T>
{
	void Receive(T item);
}

// Implements one member of a generic interface twice.
public class Mailbox : IReceiver<int>, IReceiver<string>
{
	public void Receive(int item)
	{
	}

	void IReceiver<string>.Receive(string item)
	{
	}
}

public class Store<T>
{
	public virtual void Keep(T item)
	{
	}
}

public class NumberStore : Store<int>
{
	public override void Keep(int item) => base.Keep(item);
}

public interface IMaker<TSelf>
	where TSelf : IMaker<TSelf>
{
	static abstract TSelf Make();
}

public readonly struct Coin : IMaker<Coin>
{
	public static Coin Make() => default;
}

// Nothing here says that this has anything to do with an interface. Classes in another project do.
public class Engine
{
	public virtual void Start()
	{
	}

	public void Run(int times)
	{
	}
}

public class TurboEngine : Engine
{
	public override void Start()
	{
	}
}
