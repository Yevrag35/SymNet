namespace Contracts;

[AttributeUsage(AttributeTargets.All)]
public sealed class MarkAttribute : Attribute
{
	public MarkAttribute(int level)
	{
		this.Level = level;
	}

	public int Level { get; }
}

public static class Tools
{
	public static int Measure(Gear gear) => gear.Teeth;
}

public class Gear
{
	public Gear()
		: this(8)
	{
	}

	public Gear(int teeth)
	{
		this.Teeth = teeth;
	}

	public int Teeth { get; }

	public static Gear operator +(Gear left, Gear right) => new(left.Teeth + right.Teeth);

	public class Tooth
	{
	}
}

public static class StoreExtensions
{
	extension<T>(Store<T> store)
	{
		public void KeepTwice(T item)
		{
			store.Keep(item);
			store.Keep(item);
		}
	}
}

// The compiler overrides this method in every record that derives from this one.
public record Note
{
	public override string ToString() => "A note.";
}

public record Memo : Note;
