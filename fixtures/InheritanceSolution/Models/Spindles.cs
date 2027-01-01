using Contracts;

namespace Models;

public class SpindleUses
{
	public void Chain(Spindle? spindle, Spindle other)
	{
		_ = spindle?.Turn()[1];
		_ = spindle?.Next[^2];
		_ = spindle?["a"][3];
		_ = spindle?[1..][4];
		_ = spindle?[5][6];
		_ = spindle?[7];
		_ = spindle?[8]?[9];
		_ = spindle?.Next?.Next[10].Number;
		spindle?.Next[11] = other;
	}

	public void Nest(Spindle spindle)
	{
		_ = spindle[20][21][22];
		_ = (spindle[23])[^24];
		_ = spindle[25]![26];
		spindle[27][28] = spindle;
		spindle[29][30] ??= spindle;
		(spindle[31][32], _) = (spindle, 0);
		_ = spindle["b"]["c"][33];
	}

	public void Initialize(Spindle other)
	{
		_ = new Spindle { [1] = other, [^2] = other };
		_ = new Spindle { [3] = { Number = 4 } };
		_ = new Spindle { Next = { [5] = other } };
	}

	/// <summary>See <see cref="Spindle.this[int]"/>.</summary>
	public void Document()
	{
	}
}
