namespace Contracts;

// The compiler lets code use an Index or a Range with each of these, except that Log declares its own indexers for them.
public class Tape
{
	public virtual int Length => 10;

	public int Number => 1;

	public virtual Tape this[int index]
	{
		get => this;
		set { }
	}

	public virtual Tape Slice(int start, int length) => this;

	public Tape Slice(int start) => this.Slice(start, this.Length - start);
}

public class Reel : Tape
{
	public override int Length => 20;

	public override Tape this[int index]
	{
		get => this;
		set { }
	}

	public override Tape Slice(int start, int length) => this;
}

public interface ITrack
{
	int Count { get; }

	int this[int index] { get; }

	ITrack Slice(int start, int length);
}

public class Log
{
	public int Length => 10;

	public int this[int index] => index;

	public int this[Index index]
	{
		get => 0;
		set { }
	}

	public string this[Range range] => "";

	public Log Slice(int start, int length) => this;
}

// The compiler prefers Length.
public class Roll<T>
{
	public int Count => 10;

	public int Length => 10;

	public Roll<T> this[int index] => this;

	public Roll<T> Slice(int start, int length) => this;
}

// Another project adds what these three need.
public class Strip
{
	public int Length => 10;
}

public class Band<T>
{
}

public class Ribbon
{
	public int Count => 10;
}

public class Beam
{
	public int Count => 10;
}
