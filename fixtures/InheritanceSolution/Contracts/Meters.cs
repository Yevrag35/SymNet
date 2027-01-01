namespace Contracts;

// Counts how often its length is read.
public class Meter
{
	public int Reads { get; private set; }

	public int Length
	{
		get
		{
			this.Reads++;

			return 10;
		}
	}

	public int this[int index]
	{
		get => index;
		set { }
	}

	public int Slice(int start, int length) => start + length;
}

// A test runs each of these to see whether it reads the length.
public static class MeterUses
{
	public static int FromEnd(Meter meter) => meter[^1];
	public static int FromEndInParentheses(Meter meter) => meter[(^1)];
	public static int FromEndByShort(Meter meter) => meter[^One()];
	public static int IndexFromMethod(Meter meter) => meter[Second()];
	public static int IndexFromCast(Meter meter) => meter[(Index)1];
	public static int IndexFromShort(Meter meter) => meter[(Index)One()];
	public static int IndexFromChecked(Meter meter) => meter[checked((Index)1)];
	public static int IndexFromConstructor(Meter meter) => meter[new Index(1)];
	public static int IndexFromStartConstructor(Meter meter) => meter[new Index(1, false)];
	public static int IndexFromEndConstructor(Meter meter) => meter[new Index(1, true)];
	public static int IndexFromReorderedConstructor(Meter meter) => meter[new Index(fromEnd: false, value: 1)];
	public static int IndexFromCondition(Meter meter) => meter[meter.Reads == 0 ? (Index)1 : ^1];
	public static int IndexFromProperty(Meter meter) => meter[Index.Start];
	public static int IndexFromDefault(Meter meter) => meter[default(Index)];
	public static int Numbers(Meter meter) => meter[1..3];
	public static int NumbersInParentheses(Meter meter) => meter[((1)..(3))];
	public static int NumbersNotNull(Meter meter) => meter[(1..3)!];
	public static int Shorts(Meter meter) => meter[One()..3];
	public static int Casts(Meter meter) => meter[(Index)1..(Index)3];
	public static int Constructors(Meter meter) => meter[new Index(1)..new Index(3, false)];
	public static int OnlyEnd(Meter meter) => meter[..3];
	public static int OnlyEndFromEnd(Meter meter) => meter[..^3];
	public static int OnlyStart(Meter meter) => meter[1..];
	public static int Everything(Meter meter) => meter[..];
	public static int StartFromEnd(Meter meter) => meter[^3..9];
	public static int EndFromEnd(Meter meter) => meter[1..^1];
	public static int BothFromEnd(Meter meter) => meter[^3..^1];
	public static int EndFromMethod(Meter meter) => meter[1..Second()];
	public static int RangeFromMethod(Meter meter) => meter[Middle()];
	public static int RangeFromConstructor(Meter meter) => meter[new Range(1, 3)];
	public static int RangeFromCast(Meter meter) => meter[(Range)(1..3)];
	public static int RangeFromCondition(Meter meter) => meter[meter.Reads == 0 ? 1..3 : 2..4];
	public static int? Conditional(Meter? meter) => meter?[^1];
	public static int? ConditionalNumbers(Meter? meter) => meter?[1..3];
	public static int Written(Meter meter) => meter[^1] = 2;
	public static int WrittenAtStart(Meter meter) => meter[(Index)1] = 2;
	public static int Changed(Meter meter) => meter[^1] += 2;
	public static int PlainNumber(Meter meter) => meter[1];
	public static int PlainCall(Meter meter) => meter.Slice(1, 2);

	private static short One() => 1;

	private static Index Second() => 2;

	private static Range Middle() => 1..3;
}
