namespace Members;

// Declares each kind of member that has no simple name of its own, and several overloads.
public class Counter
{
	static Counter()
	{
	}

	public Counter()
	{
	}

	public Counter(int start)
	{
	}

	~Counter()
	{
	}

	public int this[int index] => index;

	public int this[string name] => name.Length;

	public void Reset()
	{
	}

	public void Reset(int start)
	{
	}

	public void Reset<T>(List<T> starts)
	{
	}

	public void ResetAll()
	{
	}

	public static Counter operator +(Counter value) => value;

	public static Counter operator +(Counter left, Counter right) => left;

	public static Counter operator checked +(Counter left, Counter right) => right;

	public static implicit operator int(Counter value) => 0;

	public static explicit operator byte(Counter value) => 0;

	public static explicit operator checked byte(Counter value) => 1;
}
