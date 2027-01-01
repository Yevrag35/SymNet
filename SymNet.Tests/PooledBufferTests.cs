using SymNet.Buffers;

namespace SymNet.Tests;

/// <summary>
/// Tests the owner of an array from the shared pool.
/// </summary>
/// <remarks>
/// The shared pool is a different one for each type of element. A test that looks at what the pool lends next uses a type of
/// its own, so that no other test can rent or return the same arrays.
/// </remarks>
public sealed class PooledBufferTests
{
	private const int LENGTH = 100;

	[Fact]
	public void The_owner_is_a_value_that_never_allocates()
	{
		Assert.True(typeof(PooledBuffer<>).IsValueType);

		// The first round compiles everything, and gives the pool an array to lend.
		_ = Measure();

		Assert.Equal(0, Measure());

		static long Measure()
		{
			long before = GC.GetAllocatedBytesForCurrentThread();
			using (PooledBuffer<Allocated> buffer = new(LENGTH))
			{
				buffer.Span.Clear();
				buffer.Memory.Span.Clear();
				buffer.Array[0] = default;
			}

			return GC.GetAllocatedBytesForCurrentThread() - before;
		}
	}

	[Theory]
	[InlineData(1)]
	[InlineData(LENGTH)]
	[InlineData(50_000)]
	public void The_span_and_the_memory_have_the_requested_length_and_share_the_array(int length)
	{
		using PooledBuffer<int> buffer = new(length);
		buffer.Array[length - 1] = 1;
		buffer.Span[0] += 2;

		Assert.Equal(length, buffer.Length);
		Assert.Equal(length, buffer.Span.Length);
		Assert.Equal(length, buffer.Memory.Length);
		Assert.True(buffer.Array.Length >= length);
		Assert.True(buffer.Span.Overlaps(buffer.Array, out int spanOffset));
		Assert.True(buffer.Memory.Span.Overlaps(buffer.Array, out int memoryOffset));
		Assert.Equal(0, spanOffset);
		Assert.Equal(0, memoryOffset);
	}

	[Fact]
	public void A_buffer_without_elements_and_the_default_one_are_empty()
	{
		PooledBuffer<int> none = new(0);
		PooledBuffer<int> uninitialized = default;

		AssertEmpty(in none);
		AssertEmpty(in uninitialized);

		none.Dispose();
		uninitialized.Dispose();
	}

	[Fact]
	public void A_negative_length_is_rejected()
	{
		_ = Assert.Throws<ArgumentOutOfRangeException>(static () => new PooledBuffer<int>(-1));
	}

	[Fact]
	public void Disposing_the_owner_again_does_not_return_the_array_again()
	{
		PooledBuffer<DisposedTwice> buffer = new(LENGTH);
		buffer.Dispose();
		AssertEmpty(in buffer);
		buffer.Dispose();

		AssertLendsDifferentArrays<DisposedTwice>();
	}

	[Fact]
	public void Disposing_early_in_a_using_declaration_does_not_return_the_array_again()
	{
		DisposeEarly();

		AssertLendsDifferentArrays<DisposedEarly>();

		static void DisposeEarly()
		{
			using PooledBuffer<DisposedEarly> buffer = new(LENGTH);
			buffer.Dispose();
			AssertEmpty(in buffer);
		}
	}

	[Fact]
	public void A_method_that_gets_the_owner_by_reference_can_dispose_it()
	{
		PooledBuffer<DisposedByReference> buffer = new(LENGTH);
		Finish(ref buffer);
		buffer.Dispose();

		AssertLendsDifferentArrays<DisposedByReference>();

		static void Finish(ref PooledBuffer<DisposedByReference> buffer)
		{
			buffer.Dispose();
		}
	}

	/// <summary>
	/// This is why only one variable may own a buffer: a copy can't know that the array was returned.
	/// </summary>
	[Fact]
	public void A_copy_shares_the_array_and_still_refers_to_it_after_the_owner_was_disposed()
	{
		PooledBuffer<Copied> owner = new(LENGTH);
		PooledBuffer<Copied> copy = owner;
		Copied[] array = owner.Array;
		owner.Dispose();

		AssertEmpty(in owner);
		Assert.Same(array, copy.Array);
		Assert.Equal(LENGTH, copy.Length);
	}

	/// <summary>
	/// The compiler makes these copies without a warning, so the owner has to be disposed in another way.
	/// </summary>
	[Fact]
	public void Disposing_a_hidden_copy_leaves_the_owner_as_it_was()
	{
		Holder holder = new();
		PooledBuffer<HiddenCopy> parameter = new(LENGTH);
		PooledBuffer<HiddenCopy> converted = new(LENGTH);
		holder.Buffer.Dispose();
		DisposeReadOnly(in parameter);
		((IDisposable)converted).Dispose();

		Assert.Equal(LENGTH, holder.Buffer.Length);
		Assert.Equal(LENGTH, parameter.Length);
		Assert.Equal(LENGTH, converted.Length);

		static void DisposeReadOnly(in PooledBuffer<HiddenCopy> buffer)
		{
			buffer.Dispose();
		}
	}

	[Fact]
	public void The_pool_does_not_keep_references()
	{
		object[] objects = Use<object>(new object());
		(int, string)[] tuples = Use((1, "text"));

		Assert.All(objects, Assert.Null);
		Assert.All(tuples, static tuple => Assert.Equal(default, tuple));
	}

	[Fact]
	public void Elements_without_references_are_not_cleared()
	{
		NotCleared[] array = Use(new NotCleared(1));

		Assert.All(array, static element => Assert.Equal(1, element.Value));
	}

	[Fact]
	public void An_exception_returns_the_array()
	{
		ReturnedAfterException[]? array = null;
		_ = Assert.Throws<InvalidOperationException>(Fail);

		// Returning it is what clears it.
		Assert.Null(array![0].Text);

		void Fail()
		{
			using PooledBuffer<ReturnedAfterException> buffer = new(LENGTH);
			array = buffer.Array;
			array[0] = new ReturnedAfterException("text");

			throw new InvalidOperationException();
		}
	}

	[Fact]
	public async Task A_buffer_can_be_used_across_an_await()
	{
		byte[] expected = [.. Enumerable.Range(0, LENGTH).Select(static i => (byte)i)];
		using MemoryStream stream = new(expected);
		AcrossAwait[] array;
		using (PooledBuffer<byte> buffer = new(LENGTH))
		using (PooledBuffer<AcrossAwait> references = new(LENGTH))
		{
			array = references.Array;
			references.Span[0] = new AcrossAwait("text");
			await stream.ReadExactlyAsync(buffer.Memory, TestContext.Current.CancellationToken);
			await Task.Yield();

			Assert.Equal(expected, buffer.Span.ToArray());
			Assert.Equal("text", references.Span[0].Text);
			Assert.Same(array, references.Array);
		}

		Assert.Null(array[0].Text);
	}

	private static void AssertEmpty<T>(in PooledBuffer<T> buffer)
	{
		Assert.Empty(buffer.Array);
		Assert.Equal(0, buffer.Length);
		Assert.True(buffer.Memory.IsEmpty);
		Assert.True(buffer.Span.IsEmpty);
	}

	/// <summary>
	/// Asserts that the pool doesn't have the same array twice.
	/// </summary>
	private static void AssertLendsDifferentArrays<T>()
	{
		T[] first = ArrayPool<T>.Shared.Rent(LENGTH);
		T[] second = ArrayPool<T>.Shared.Rent(LENGTH);

		Assert.NotSame(first, second);
	}

	/// <summary>
	/// Fills the whole array of a buffer, including what is after its length, and returns the array after the buffer is
	/// disposed. No other code may do that.
	/// </summary>
	private static T[] Use<T>(T value)
	{
		using PooledBuffer<T> buffer = new(LENGTH);
		Array.Fill(buffer.Array, value);

		return buffer.Array;
	}

	private readonly record struct AcrossAwait(string? Text);

	private readonly record struct Allocated;

	private readonly record struct Copied;

	private readonly record struct DisposedByReference;

	private readonly record struct DisposedEarly;

	private readonly record struct DisposedTwice;

	private readonly record struct HiddenCopy;

	private readonly record struct NotCleared(int Value);

	private readonly record struct ReturnedAfterException(string? Text);

	private sealed class Holder
	{
		public readonly PooledBuffer<HiddenCopy> Buffer = new(LENGTH);
	}
}
