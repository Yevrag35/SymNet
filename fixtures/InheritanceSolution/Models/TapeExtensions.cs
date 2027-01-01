using Contracts;

namespace Models;

// C# 15 also lets extension members take part in these patterns.
public static class TapeExtensions
{
	extension(Strip strip)
	{
		public int this[int index] => index;

		public Strip Slice(int start, int length) => strip;
	}

	extension<T>(Band<T> band)
	{
		public int Length => 10;

		public int this[int index] => index;

		public Band<T> Slice(int start, int length) => band;
	}

	extension(Beam beam)
	{
		public int this[int index] => index;

		public Beam Slice(int start, int length) => beam;
	}

	public static Ribbon Slice(this Ribbon ribbon, int start, int length) => ribbon;
}
