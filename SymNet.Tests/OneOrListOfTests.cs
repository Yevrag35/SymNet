using SymNet.Analysis;

namespace SymNet.Tests;

/// <summary>
/// Tests the sequence that only needs a list for more than one value.
/// </summary>
public sealed class OneOrListOfTests
{
	private static readonly string[] s_values = ["a", "b", "c", "d", "e", "f"];

	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(6)]
	public void Values_are_counted_and_enumerated_in_the_order_they_were_added(int count)
	{
		OneOrListOf<string> values = Create(count);

		Assert.Equal(count, values.Count);
		Assert.Equal(s_values[..count], ToArray(values));
	}

	[Fact]
	public void Adding_to_an_empty_or_a_single_value_leaves_the_original_as_it_was()
	{
		OneOrListOf<string> empty = default;
		OneOrListOf<string> one = empty.Add("a");
		OneOrListOf<string> two = one.Add("b");
		OneOrListOf<string> other = one.Add("c");

		Assert.Equal(0, empty.Count);
		Assert.Equal(["a"], ToArray(one));
		Assert.Equal(["a", "b"], ToArray(two));
		Assert.Equal(["a", "c"], ToArray(other));
	}

	[Fact]
	public void Values_added_while_enumerating_are_left_out()
	{
		OneOrListOf<string> values = Create(2);
		List<string> seen = [];
		foreach (string value in values)
		{
			seen.Add(value);
			values = values.Add(value);
		}

		Assert.Equal(["a", "b"], seen);
		Assert.Equal(["a", "b", "a", "b"], ToArray(values));
	}

	[Fact]
	public void Null_is_not_a_value()
	{
		_ = Assert.Throws<ArgumentNullException>(static () => default(OneOrListOf<string>).Add(null!));
	}

	[Fact]
	public void Nothing_is_allocated_for_fewer_than_two_values()
	{
		// The first round makes sure that everything is compiled.
		_ = Measure(1);

		Assert.Equal(0, Measure(0));
		Assert.Equal(0, Measure(1));
		Assert.NotEqual(0, Measure(2));
		Assert.Equal(2 * IntPtr.Size, Unsafe.SizeOf<OneOrListOf<string>>());

		static long Measure(int count)
		{
			long before = GC.GetAllocatedBytesForCurrentThread();
			int length = 0;
			foreach (string value in Create(count))
			{
				length += value.Length;
			}

			long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
			Assert.Equal(count, length);

			return allocated;
		}
	}

	private static OneOrListOf<string> Create(int count)
	{
		OneOrListOf<string> values = default;
		for (int i = 0; i < count; i++)
		{
			values = values.Add(s_values[i]);
		}

		return values;
	}

	private static string[] ToArray(OneOrListOf<string> values)
	{
		List<string> result = [];
		foreach (string value in values)
		{
			result.Add(value);
		}

		return [.. result];
	}
}
