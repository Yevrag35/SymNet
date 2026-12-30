using Tool = App.Gadget;

namespace App;

public class Gadget : Exception
{
	public int Count;

	public event Action? Changed;

	public int Size { get; set; }

	public int this[int index]
	{
		get => index;
		set { }
	}

	public static void Run() => Console.WriteLine();

	public void Raise() => Changed?.Invoke();

	public class Part
	{
	}
}

public class SpecialGadget : Gadget
{
}

/// <summary>Uses a <see cref="Gadget"/> for something different on each line.</summary>
public class TypeUsages<T>
	where T : Gadget
{
	private readonly Gadget? _first;

	public Gadget[] All { get; } = new Gadget[2];

	public List<Gadget> Listed => [];

	public (Gadget Made, int Number) Make(int number) => (new Gadget(), number);

	public object? Convert(object any, Tool tool)
	{
		App.Gadget cast = (Gadget)any;
		Gadget created = new();
		foreach (Gadget each in this.All)
		{
			Gadget.Run();
		}

		try
		{
			_ = any is Gadget;
			_ = any is not Gadget { Size: 1 };
		}
		catch (Gadget)
		{
			_ = new App.Gadget.Part();
		}

		Console.WriteLine(typeof(Gadget));
		Console.WriteLine(nameof(Gadget.Size));
		Console.WriteLine(default(Gadget));

		return any as Gadget;
	}
}

/// <summary>Uses <see cref="Gadget.Count"/> and other members for something different on each line.</summary>
public class MemberUsages
{
	public void Change(Gadget gadget, Gadget? other)
	{
		gadget.Count = gadget.Count + 1;
		gadget.Count += 2;
		gadget.Count++;
		(gadget.Count, _) = (3, 4);
		_ = int.TryParse("5", out gadget.Count);
		_ = Interlocked.Increment(ref gadget.Count);
		ref int count = ref gadget.Count;
		other?.Count = 6;
		_ = new Gadget { Count = 7 };
		_ = gadget is { Count: 8 };
		_ = nameof(gadget.Count);
		_ = new { gadget.Count };

		gadget[0] = gadget[1];
		gadget[2]++;

		gadget.Changed += gadget.Raise;
		gadget.Changed -= gadget.Raise;
		gadget.Raise();
		other?.Raise();
	}
}
