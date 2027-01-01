using SymNet.Buffers;

namespace SymNet.Tests;

/// <summary>
/// Tests the buffer that is either on the stack or from the shared pool.
/// </summary>
/// <remarks>
/// The shared pool is a different one for each type of element. A test that looks at what the pool lends next uses a type of
/// its own, so that no other test can rent or return the same arrays.
/// </remarks>
public sealed class RentedBufferTests
{
	private const int MAX_STACKALLOC = 64;

	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(MAX_STACKALLOC)]
	[InlineData(MAX_STACKALLOC + 1)]
	[InlineData(50_000)]
	public void The_span_has_the_requested_length_wherever_the_memory_comes_from(int length)
	{
		using RentedBuffer<char> buffer = length <= MAX_STACKALLOC ? new(stackalloc char[length]) : new(length);
		buffer.Span.Fill('x');

		Assert.Equal(length, buffer.Span.Length);
		Assert.Equal(new string('x', length), buffer.Span.ToString());
	}

	[Theory]
	[InlineData(MAX_STACKALLOC)]
	[InlineData(MAX_STACKALLOC + 1)]
	public void The_owner_never_allocates(int length)
	{
		// The first round compiles everything, and gives the pool an array to lend.
		_ = Measure(length);

		Assert.Equal(0, Measure(length));

		static long Measure(int length)
		{
			long before = GC.GetAllocatedBytesForCurrentThread();
			using (RentedBuffer<Allocated> buffer = length <= MAX_STACKALLOC ? new(stackalloc Allocated[length]) : new(length))
			{
				buffer.Span.Clear();
			}

			return GC.GetAllocatedBytesForCurrentThread() - before;
		}
	}

	[Fact]
	public void Memory_of_the_caller_is_neither_cleared_nor_given_to_the_pool()
	{
		Owned[] storage = ArrayPool<Owned>.Shared.Rent(MAX_STACKALLOC);
		storage[0] = new Owned("text");
		RentedBuffer<Owned> buffer = new(storage);
		buffer.Span[1] = new Owned("more");
		buffer.Dispose();

		Assert.True(buffer.Span.IsEmpty);
		Assert.Equal("text", storage[0].Text);
		Assert.Equal("more", storage[1].Text);
		Assert.NotSame(storage, ArrayPool<Owned>.Shared.Rent(MAX_STACKALLOC));
	}

	[Fact]
	public void A_negative_length_is_rejected()
	{
		_ = Assert.Throws<ArgumentOutOfRangeException>(static () =>
		{
			using RentedBuffer<int> buffer = new(-1);
		});
	}

	[Fact]
	public void Disposing_the_owner_again_does_not_return_the_array_again()
	{
		RentedBuffer<DisposedTwice> buffer = new(MAX_STACKALLOC);
		buffer.Dispose();
		Assert.True(buffer.Span.IsEmpty);
		buffer.Dispose();

		DisposedTwice[] first = ArrayPool<DisposedTwice>.Shared.Rent(MAX_STACKALLOC);
		DisposedTwice[] second = ArrayPool<DisposedTwice>.Shared.Rent(MAX_STACKALLOC);

		Assert.NotSame(first, second);
	}

	[Fact]
	public void The_pool_does_not_keep_references()
	{
		RentedBuffer<Cleared> buffer = new(MAX_STACKALLOC);

		// No other code may use the span after the buffer is disposed.
		Span<Cleared> span = buffer.Span;
		span.Fill(new Cleared("text"));
		buffer.Dispose();

		Assert.All(span.ToArray(), static element => Assert.Null(element.Text));
	}

	[Fact]
	public void Elements_without_references_are_not_cleared()
	{
		RentedBuffer<NotCleared> buffer = new(MAX_STACKALLOC);
		Span<NotCleared> span = buffer.Span;
		span.Fill(new NotCleared(1));
		buffer.Dispose();

		Assert.All(span.ToArray(), static element => Assert.Equal(1, element.Value));
	}

	private readonly record struct Allocated;

	private readonly record struct Cleared(string? Text);

	private readonly record struct DisposedTwice;

	private readonly record struct NotCleared(int Value);

	private readonly record struct Owned(string? Text);
}
