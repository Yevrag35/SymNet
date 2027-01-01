using SymNet.Buffers;

namespace SymNet.Tests;

/// <summary>
/// Tests the access to spans without bounds checks against the same access with them.
/// </summary>
public sealed class SpanMarshalTests
{
	private static readonly string[] s_values = ["a", "b", "c", "d", "e"];

	[Fact]
	public void A_reference_is_to_the_element_itself()
	{
		string[] array = [.. s_values];
		Span<string> span = array;
		ReadOnlySpan<string> readOnly = array;
		for (int i = 0; i < array.Length; i++)
		{
			unsafe
			{
				// SAFETY: 0 <= i < array.Length, which is the length of both spans.
				Assert.True(Unsafe.AreSame(ref array[i], ref span.Ref(i)));
				Assert.True(Unsafe.AreSame(in array[i], in readOnly.Ref(i)));
				span.Ref(i) += i;
			}
		}

		unsafe
		{
			// SAFETY: Both spans have elements, so there is a first one.
			Assert.True(Unsafe.AreSame(ref array[0], ref span.Ref()));
			Assert.True(Unsafe.AreSame(in array[0], in readOnly.Ref()));
		}

		Assert.Equal(["a0", "b1", "c2", "d3", "e4"], array);
	}

	[Fact]
	public void A_slice_is_the_same_as_a_checked_one()
	{
		Span<string> span = s_values.AsSpan();
		ReadOnlySpan<string> readOnly = s_values;
		for (int start = 0; start <= span.Length; start++)
		{
			for (int length = 0; length <= span.Length - start; length++)
			{
				unsafe
				{
					// SAFETY: start and length aren't negative, and the loops keep start + length <= span.Length, which is the
					// length of both spans.
					Assert.True(span.Slice(start, length) == span.UnsafeSlice(start, length));
					Assert.True(readOnly.Slice(start, length) == readOnly.UnsafeSlice(start, length));
				}
			}
		}
	}

#if DEBUG
	// A Release build has no assertions, so these calls would access memory outside the span.

	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(5)]
	public void A_debug_build_rejects_the_same_indexes_as_a_checked_access(int count)
	{
		foreach (int index in (int[])[int.MinValue, -1, 0, 1, count - 1, count, count + 1, int.MaxValue])
		{
			bool isValid = index >= 0 && index < count;

			Assert.Equal(isValid, IsAccepted(() =>
			{
				Span<string> span = s_values.AsSpan(0, count);

				// SAFETY: An index outside the span fails the assertion, which throws before anything uses the index.
				_ = unsafe(span.Ref(index));
			}));
			Assert.Equal(isValid, IsAccepted(() =>
			{
				ReadOnlySpan<string> span = s_values.AsSpan(0, count);

				// SAFETY: An index outside the span fails the assertion, which throws before anything uses the index.
				_ = unsafe(span.Ref(index));
			}));
		}
	}

	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(5)]
	public void A_debug_build_rejects_the_same_ranges_as_a_checked_slice(int count)
	{
		int[] numbers = [int.MinValue, -count, -1, .. Enumerable.Range(0, count + 2), int.MaxValue - 1, int.MaxValue];
		int rejected = 0;
		foreach (int start in numbers)
		{
			foreach (int length in numbers)
			{
				bool isValid = start >= 0 && length >= 0 && (long)start + length <= count;
				rejected += isValid ? 0 : 1;

				Assert.Equal(isValid, IsAccepted(() =>
				{
					Span<string> span = s_values.AsSpan(0, count);

					// SAFETY: A range outside the span fails an assertion, which throws before anything uses the range.
					_ = unsafe(span.UnsafeSlice(start, length));
				}));
				Assert.Equal(isValid, IsAccepted(() =>
				{
					ReadOnlySpan<string> span = s_values.AsSpan(0, count);

					// SAFETY: A range outside the span fails an assertion, which throws before anything uses the range.
					_ = unsafe(span.UnsafeSlice(start, length));
				}));
			}
		}

		Assert.NotEqual(0, rejected);
	}

	[Fact]
	public void A_debug_build_rejects_a_negative_length_whose_range_ends_inside_the_span()
	{
		Assert.False(IsAccepted(static () =>
		{
			// SAFETY: The negative length fails an assertion, which throws before anything uses the range.
			_ = unsafe(s_values.AsSpan().UnsafeSlice(5, -3));
		}));
	}

	private static bool IsAccepted(Action access)
	{
		return Record.Exception(access) switch
		{
			null => true,
			Xunit.Sdk.TraceAssertException => false,
			Exception other => throw new InvalidOperationException("The access failed in another way.", other),
		};
	}
#endif
}
