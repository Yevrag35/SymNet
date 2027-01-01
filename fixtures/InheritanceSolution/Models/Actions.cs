using Contracts;

namespace Models;

// Another file says what Deed and DeedBase are, so the names of the types don't appear in this one.
public class Heist : Deed
{
	public event EventHandler? Done;

	public int Cost => 3;

	public int this[int index] => index;

	public void Run(int times) => this.Done?.Invoke(this, EventArgs.Empty);

	public void Stop()
	{
	}
}

public class Raid : DeedBase
{
	public override event EventHandler? Done;

	public override int Cost => 4;

	public override int this[int index] => base[index];

	public override void Run(int times) => this.Done?.Invoke(this, EventArgs.Empty);
}

// Gets one member from a base class that doesn't implement the interface, and another from the interface itself.
public class Motor : Engine, Deed
{
	public event EventHandler? Done
	{
		add { }
		remove { }
	}

	public int Cost => 5;

	public int this[int index] => index;
}

// Two target frameworks of the other project declare the interface, and this project only sees the newer one.
public class Car : Engine, Plugins.IStartable
{
}

public class Encore : Plugins.Stunt
{
	public override void Run(int times)
	{
	}
}

public class CopperStore : IntStore
{
	public override void Keep(int item)
	{
	}
}

// Gets the member from a class of .NET.
public class Bag : List<int>, IBag
{
}

public interface IBag
{
	void Add(int item);
}
