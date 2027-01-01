namespace Contracts;

// The members of these classes record their IDs when code uses them.
public class Gauge(int length, int first, ICollection<string> used)
{
	public int Length => used.Record("P:Contracts.Gauge.Length", length);

	public int this[int index] => used.Record("P:Contracts.Gauge.Item(System.Int32)", first + index);

	public Segment Slice(int start, int count) =>
		used.Record("M:Contracts.Gauge.Slice(System.Int32,System.Int32)", new Segment(count, first + start, used));
}

// What a slice of the others is. It is another class, so that a test can tell them apart.
public class Segment(int length, int first, ICollection<string> used)
{
	public int Size => length;

	public int Count => used.Record("P:Contracts.Segment.Count", length);

	public int this[int index] => used.Record("P:Contracts.Segment.Item(System.Int32)", first + index);

	public Segment Slice(int start, int count) =>
		used.Record("M:Contracts.Segment.Slice(System.Int32,System.Int32)", new Segment(count, first + start, used));

	public void Deconstruct(out int size, out int start)
	{
		size = length;
		start = first;
	}
}

// Declares its own indexers for an index and a range.
public class Dial(int length, int first, ICollection<string> used)
{
	public int Length => used.Record("P:Contracts.Dial.Length", length);

	public int this[int index] => used.Record("P:Contracts.Dial.Item(System.Int32)", first + index);

	public int this[Index index] => used.Record("P:Contracts.Dial.Item(System.Index)", first + index.GetOffset(length));

	public Segment this[Range range] =>
		used.Record("P:Contracts.Dial.Item(System.Range)", new Segment(range.GetOffsetAndLength(length).Length, first, used));
}

// Has elements that can be null, and that list patterns can look into.
public class Shelf(int length, int first, ICollection<string> used)
{
	public int Count => used.Record("P:Contracts.Shelf.Count", length);

	public Gauge this[int index] =>
		used.Record("P:Contracts.Shelf.Item(System.Int32)", new Gauge(index + 1, first, used));
}

// Has elements that can't be null.
public class Grid(int length, int first, ICollection<string> used)
{
	public int Length => used.Record("P:Contracts.Grid.Length", length);

	public Cell this[int index] => used.Record("P:Contracts.Grid.Item(System.Int32)", new Cell(index + 1, first, used));

	public Cell Slice(int start, int count) =>
		used.Record("M:Contracts.Grid.Slice(System.Int32,System.Int32)", new Cell(count, first, used));
}

// Has elements that are values, but can be null anyway.
public class Chart(int length, int first, ICollection<string> used)
{
	public int Count => used.Record("P:Contracts.Chart.Count", length);

	public int? this[int index] => used.Record<int?>("P:Contracts.Chart.Item(System.Int32)", first == 0 ? null : index);
}

public readonly struct Cell(int length, int first, ICollection<string> used)
{
	public int Size => length;

	public int Length => used.Record("P:Contracts.Cell.Length", length);

	public int this[int index] => used.Record("P:Contracts.Cell.Item(System.Int32)", first + index);
}

// A test runs each of these with lists of several lengths.
public static class GaugeUses
{
	public static bool Empty(Gauge gauge) => gauge is [];
	public static bool Discard(Gauge gauge) => gauge is [_];
	public static bool Discards(Gauge gauge) => gauge is [_, _];
	public static bool DiscardAndSlice(Gauge gauge) => gauge is [_, ..];
	public static bool SliceAndDiscard(Gauge gauge) => gauge is [.., _];
	public static bool DiscardedVariable(Gauge gauge) => gauge is [var _];
	public static bool DiscardedType(Gauge gauge) => gauge is [int _];
	public static bool OnlyType(Gauge gauge) => gauge is [int];
	public static bool OnlyBaseType(Gauge gauge) => gauge is [object];
	public static bool OnlyBraces(Gauge gauge) => gauge is [{ }];
	public static bool AnythingOr(Gauge gauge) => gauge is [1 or _];
	public static bool AnythingAnd(Gauge gauge) => gauge is [_ and 1];
	public static bool Number(Gauge gauge) => gauge is [1];
	public static bool OtherNumber(Gauge gauge) => gauge is [not 1];
	public static bool NumberAndSlice(Gauge gauge) => gauge is [1, ..];
	public static bool SliceAndNumber(Gauge gauge) => gauge is [.., 2];
	public static bool Greater(Gauge gauge) => gauge is [_, > 1];
	public static bool Variable(Gauge gauge) => gauge is [var element] && element > 0;
	public static bool Not(Gauge gauge) => gauge is not [1, ..];

	public static bool BareSlice(Gauge gauge) => gauge is [..];
	public static bool NamedList(Gauge gauge) => gauge is [..] named && named is not null;
	public static bool DiscardedSlice(Gauge gauge) => gauge is [.. _];
	public static bool DiscardedSliceVariable(Gauge gauge) => gauge is [.. var _];
	public static bool SliceOfType(Gauge gauge) => gauge is [.. Segment];
	public static bool SliceOfBaseType(Gauge gauge) => gauge is [.. object];
	public static bool SliceOfOtherType(Gauge gauge) => gauge is [.. IFormattable];
	public static bool SliceInBraces(Gauge gauge) => gauge is [.. { }];
	public static bool SliceWithDiscard(Gauge gauge) => gauge is [.. { Size: _ }];
	public static bool SliceInDiscards(Gauge gauge) => gauge is [.. (_, _)];
	public static bool CapturedSlice(Gauge gauge) => gauge is [.. var rest] && rest.Size > 0;
	public static bool CapturedRest(Gauge gauge) => gauge is [_, .. var rest] && rest.Size > 0;
	public static bool CapturedMiddle(Gauge gauge) => gauge is [1, .. var middle, _] && middle.Size > 0;
	public static bool CapturedByBraces(Gauge gauge) => gauge is [.. { } rest] && rest.Size > 0;
	public static bool SliceWithNumber(Gauge gauge) => gauge is [.. { Size: 1 }];
	public static bool SliceInParts(Gauge gauge) => gauge is [.. (_, 1)];
	public static bool SliceNotNull(Gauge gauge) => gauge is [.. not null];

	public static bool SliceThatIsEmpty(Gauge gauge) => gauge is [.. []];
	public static bool SliceThatIsNotEmpty(Gauge gauge) => gauge is [.. not []];
	public static bool SliceOfDiscard(Gauge gauge) => gauge is [_, .. [_]];
	public static bool SliceOfDiscardAndSlice(Gauge gauge) => gauge is [.. [_, ..]];
	public static bool SliceOfSlice(Gauge gauge) => gauge is [.. [..]];
	public static bool SliceOfEmptySlice(Gauge gauge) => gauge is [.. [.. []]];
	public static bool SliceOfNumber(Gauge gauge) => gauge is [.. [1, ..]];
	public static bool SliceOfSliceOfNumber(Gauge gauge) => gauge is [.. [.. [1]]];
	public static bool SliceOfEither(Gauge gauge) => gauge is [.. ([] or [_])];
	public static bool SliceOfEitherNumber(Gauge gauge) => gauge is [.. ([] or [1])];
	public static bool NamedSlice(Gauge gauge) => gauge is [.. [] rest] && rest.Size == 0;
	public static bool NamedSliceOfNumber(Gauge gauge) => gauge is [.. [1] rest] && rest.Size == 1;
	public static bool SliceOfBoth(Gauge gauge) => gauge is [.. ([_, ..] and [.., 1])];

	public static bool DialEmpty(Dial dial) => dial is [];
	public static bool DialDiscard(Dial dial) => dial is [_, ..];
	public static bool DialBareSlice(Dial dial) => dial is [..];
	public static bool DialNumber(Dial dial) => dial is [.., 2];
	public static bool DialCapturedSlice(Dial dial) => dial is [.. var rest] && rest.Size > 0;
	public static bool DialDiscardedSlice(Dial dial) => dial is [1, .. _];
	public static bool DialSliceThatIsEmpty(Dial dial) => dial is [.. []];
	public static bool DialSliceOfNumber(Dial dial) => dial is [.. [1, ..]];

	public static bool ShelfOfEmpty(Shelf shelf) => shelf is [[]];
	public static bool ShelfOfDiscard(Shelf shelf) => shelf is [[_], ..];
	public static bool ShelfOfNumber(Shelf shelf) => shelf is [[1], ..];
	public static bool ShelfOfSlice(Shelf shelf) => shelf is [[..]];
	public static bool ShelfOfCapturedSlice(Shelf shelf) => shelf is [[.. var rest]] && rest.Size > 0;
	public static bool ShelfOfAnything(Shelf shelf) => shelf is [[1] or _];
	public static bool ShelfInBraces(Shelf shelf) => shelf is [{ }];
	public static bool ShelfWithLength(Shelf shelf) => shelf is [_, { Length: > 1 }];

	public static bool GridOfEmpty(Grid grid) => grid is [[]];
	public static bool GridOfSlice(Grid grid) => grid is [[..]];
	public static bool GridOfNumber(Grid grid) => grid is [[1, ..], ..];
	public static bool GridInBraces(Grid grid) => grid is [{ }];
	public static bool GridWithDiscard(Grid grid) => grid is [{ Size: _ }];
	public static bool GridSliceOfSlice(Grid grid) => grid is [.. [..]];
	public static bool GridSliceThatIsEmpty(Grid grid) => grid is [.. []];
	public static bool GridSliceOfNumber(Grid grid) => grid is [.. [1, ..]];

	public static bool ChartDiscard(Chart chart) => chart is [_];
	public static bool ChartInBraces(Chart chart) => chart is [{ }];
	public static bool ChartOfBaseType(Chart chart) => chart is [object];
	public static bool ChartOfType(Chart chart) => chart is [int];
	public static bool ChartOfNull(Chart chart) => chart is [null, ..];

	public static T Record<T>(this ICollection<string> used, string member, T result)
	{
		used.Add(member);

		return result;
	}
}
