using System.Text;
using SymNet.Buffers;

namespace SymNet.Tests;

/// <summary>
/// Tests the builder that only allocates the strings that it creates.
/// </summary>
public sealed class SpanStringBuilderTests
{
	private const int MAX_CAPACITY = 1 << 30;

	[Theory]
	[InlineData(0, false)]
	[InlineData(7, false)]
	[InlineData(300, false)]
	[InlineData(0, true)]
	[InlineData(300, true)]
	public void Any_sequence_of_operations_gives_the_same_text_as_a_StringBuilder(int capacity, bool isRented)
	{
		Random random = new(capacity);
		Span<char> storage = stackalloc char[isRented ? 0 : capacity];
		for (int run = 0; run < 500; run++)
		{
			StringBuilder expected = new();
			SpanStringBuilder actual = isRented ? new(capacity) : new(storage);
			try
			{
				for (int step = 0; step < 15; step++)
				{
					ChangeBoth(random, expected, ref actual);

					Assert.Equal(expected.Length, actual.Length);
					Assert.Equal(expected.ToString(), actual.AsSpan());
					Assert.Equal(expected.ToString(), actual.ToString());
				}
			}
			finally
			{
				actual.Dispose();
			}
		}

		static void ChangeBoth(Random random, StringBuilder expected, ref SpanStringBuilder actual)
		{
			switch (random.Next(7))
			{
				case 0:
					_ = expected.Append('c');
					actual.Append('c');
					break;
				case 1 when actual.Length < 20_000:
					int start = random.Next(actual.Length + 1);
					_ = expected.Append(expected.ToString(start, expected.Length - start));
					actual.Append(actual.AsSpan()[start..]);
					break;
				case 2:
					int length = random.Next(actual.Length + 1);
					expected.Length = length;
					actual.Truncate(length);
					break;
				case 3 when random.Next(4) == 0:
					_ = expected.Clear();
					actual.Clear();
					break;
				default:
					string text = new((char)('a' + random.Next(26)), random.Next(random.Next(4) == 0 ? 900 : 30));
					_ = expected.Append(text);
					actual.Append(text);
					break;
			}
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void Text_stays_in_the_memory_of_the_caller_until_it_no_longer_fits(bool bySpan)
	{
		// What comes after the storage shows whether anything is written past its end.
		Span<char> memory = stackalloc char[8];
		memory.Fill('#');
		using SpanStringBuilder builder = new(memory[..4]);
		builder.Append("abc");
		if (bySpan)
		{
			builder.Append("d");
		}
		else
		{
			builder.Append('d');
		}

		Assert.Equal("abcd####", memory);

		if (bySpan)
		{
			builder.Append("e");
		}
		else
		{
			builder.Append('e');
		}

		Assert.Equal("abcde", builder.ToString());

		builder.Clear();
		builder.Append("xyz");

		Assert.Equal("xyz", builder.ToString());
		Assert.Equal("abcd####", memory);
	}

	[Theory]
	[InlineData(3)]
	[InlineData(5)]
	[InlineData(6)]
	[InlineData(300)]
	public void A_builder_can_append_its_own_text(int capacity)
	{
		using SpanStringBuilder builder = new(stackalloc char[capacity]);
		builder.Append("abc");
		builder.Append(builder.AsSpan());
		builder.Append(builder.AsSpan()[4..]);

		Assert.Equal("abcabcbc", builder.ToString());
	}

	[Fact]
	public void A_rented_builder_can_append_its_own_text_while_it_grows()
	{
		string text = string.Concat(Enumerable.Range(0, 128).Select(static number => (char)('0' + (number % 75))));
		using SpanStringBuilder builder = new(text.Length);
		builder.Append(text);
		builder.Append(builder.AsSpan());

		Assert.Equal(text + text, builder.ToString());
	}

	[Theory]
	[InlineData(10)]
	[InlineData(200)]
	[InlineData(5_000)]
	public void Only_the_results_are_allocated(int length)
	{
		string text = new('x', length);

		// The first round compiles everything, and gives the pool the arrays to lend.
		_ = Measure(text);

		long before = GC.GetAllocatedBytesForCurrentThread();
		_ = new string('x', length);
		long result = GC.GetAllocatedBytesForCurrentThread() - before;

		Assert.Equal(2 * result, Measure(text));

		static long Measure(string text)
		{
			long before = GC.GetAllocatedBytesForCurrentThread();
			using (SpanStringBuilder builder = new(stackalloc char[16]))
			{
				foreach (char value in text)
				{
					builder.Append(value);
				}

				_ = builder.ToString();
				builder.Clear();
				builder.Append(text);
				_ = builder.ToString();
			}

			return GC.GetAllocatedBytesForCurrentThread() - before;
		}
	}

	[Fact]
	public void Each_result_is_a_string_of_its_own()
	{
		using SpanStringBuilder builder = new(stackalloc char[16]);
		builder.Append("first");
		string first = builder.ToString();
		builder.Clear();
		builder.Append("other");

		Assert.Equal("first", first);
		Assert.Equal("other", builder.ToString());
	}

	[Fact]
	public void Without_text_the_result_is_the_shared_empty_string()
	{
		using SpanStringBuilder builder = default;
		builder.Append("");

		Assert.Equal(0, builder.Length);
		Assert.True(builder.AsSpan().IsEmpty);
		Assert.Same(string.Empty, builder.ToString());
	}

	[Theory]
	[InlineData(-1)]
	[InlineData(4)]
	[InlineData(int.MinValue)]
	[InlineData(int.MaxValue)]
	public void The_text_cannot_be_cut_outside_its_length(int length)
	{
		_ = Assert.Throws<ArgumentOutOfRangeException>(() =>
		{
			using SpanStringBuilder builder = new(stackalloc char[16]);
			builder.Append("abc");
			builder.Truncate(length);
		});
	}

	[Theory]
	[InlineData(0, "")]
	[InlineData(2, "ab")]
	[InlineData(3, "abc")]
	public void Appending_continues_where_the_text_was_cut(int length, string expected)
	{
		using SpanStringBuilder builder = new(stackalloc char[16]);
		builder.Append("abc");
		builder.Truncate(length);

		Assert.Equal(expected, builder.ToString());

		builder.Append("xy");

		Assert.Equal(expected + "xy", builder.ToString());
	}

	[Theory]
	[InlineData(-1)]
	[InlineData(MAX_CAPACITY + 1)]
	public void A_capacity_that_cannot_be_rented_is_rejected(int capacity)
	{
		_ = Assert.Throws<ArgumentOutOfRangeException>(() =>
		{
			using SpanStringBuilder builder = new(capacity);
		});
	}

	[Fact]
	public void Text_that_is_longer_than_a_string_can_be_is_rejected()
	{
		_ = Assert.Throws<InvalidOperationException>(static () =>
		{
			using SpanStringBuilder builder = new(stackalloc char[16]);
			builder.Append('a');

			// SAFETY: Only the first character exists. The builder rejects the length before it reads anything.
			char first = 'b';
			builder.Append(unsafe(MemoryMarshal.CreateReadOnlySpan(ref first, MAX_CAPACITY)));
		});
	}

	[Fact]
	public void A_disposed_builder_is_empty_and_does_not_return_its_array_again()
	{
		const int length = 1_000;
		SpanStringBuilder builder = new(length);
		builder.Append("abc");
		builder.Dispose();

		Assert.Equal(0, builder.Length);
		Assert.True(builder.AsSpan().IsEmpty);

		builder.Dispose();

		// The pool keeps the last array of each size for the thread that returned it, so other tests don't get in between.
		char[] first = ArrayPool<char>.Shared.Rent(length);
		char[] second = ArrayPool<char>.Shared.Rent(length);

		Assert.NotSame(first, second);

		ArrayPool<char>.Shared.Return(first);
		ArrayPool<char>.Shared.Return(second);
	}
}
