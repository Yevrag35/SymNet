namespace Contracts;

public class Spindle
{
	public int Number { get; set; }

	public Spindle Next => this;

	public Spindle this[int index]
	{
		get => this;
		set { }
	}

	public Spindle this[string name] => this;

	public int Length => 10;

	public Spindle Slice(int start, int length) => this;

	public Spindle Turn() => this;
}
