using System.Numerics;

namespace SymNet.Buffers;

/// <summary>
/// Represents text that is being built in synchronous code, without allocating anything except the resulting strings.
/// </summary>
/// <remarks>
/// <para>
/// The text starts in memory from the caller, usually from the stack, or in an array from the shared pool. When it outgrows
/// that, it moves to a larger array from the pool. A <see langword="default"/> instance is an empty builder that rents its
/// first array when something is appended.
/// </para>
/// <para>
/// A builder has exactly one owner, which is the variable that it was created in. A copy shares the array, but doesn't find
/// out when the text moves or the array is returned. Disposing both can return the same array twice, and the pool can then
/// lend it to two users at once. Pass a builder to other methods by <see langword="ref"/>. A <see langword="using"/>
/// variable can't be passed that way, so dispose that one in a <see langword="finally"/> block.
/// </para>
/// <para>
/// A span from <see cref="AsSpan"/> is only valid until the next append or until the builder is disposed.
/// <see cref="Append(ReadOnlySpan{char})"/> itself accepts such a span.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// SpanStringBuilder builder = new(stackalloc char[256]);
/// try
/// {
/// 	AppendName(ref builder, symbol);
/// 	return builder.ToString();
/// }
/// finally
/// {
/// 	builder.Dispose();
/// }
/// </code>
/// </example>
[DebuggerDisplay("{ToString(),nq}")]
[StructLayout(LayoutKind.Auto)]
internal ref struct SpanStringBuilder : IDisposable
{
	/// <summary>
	/// The largest capacity, which is the largest power of two that an array can have. No string can be that long.
	/// </summary>
	private const int MAX_CAPACITY = 1 << 30;

	/// <summary>
	/// The smallest capacity that is rented.
	/// </summary>
	private const int MIN_RENTED_CAPACITY = 128;

	// Every unchecked access relies on 0 <= _length <= _buffer.Span.Length. Both are 0 in a default and in a disposed builder.
	private RentedBuffer<char> _buffer;
	private int _length;

	/// <summary>
	/// Gets the number of characters in the text.
	/// </summary>
	/// <value>The number of characters that were appended and not removed again.</value>
	public readonly int Length => _length;

	/// <summary>
	/// Initializes a new <see cref="SpanStringBuilder"/> instance that starts in the caller's own memory.
	/// </summary>
	/// <param name="storage">The memory, usually from the stack. The builder stops using it when the text outgrows it.</param>
	public SpanStringBuilder(Span<char> storage)
	{
		_buffer = new RentedBuffer<char>(storage);
	}

	/// <summary>
	/// Initializes a new <see cref="SpanStringBuilder"/> instance that starts in an array from the shared pool.
	/// </summary>
	/// <param name="capacity">The number of characters that fit before the text has to move.</param>
	/// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="capacity"/> is negative or greater than
	/// 1,073,741,824 (2^30).</exception>
	// Not inlined, because a caller that chooses between this and the stack would otherwise contain all of the code for renting.
	[MethodImpl(MethodImplOptions.NoInlining)]
	public SpanStringBuilder(int capacity)
	{
		ArgumentOutOfRangeException.ThrowIfNegative(capacity);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(capacity, MAX_CAPACITY);
		_buffer = Rent((uint)capacity);
	}

	/// <summary>
	/// Appends a character.
	/// </summary>
	/// <param name="value">The character.</param>
	/// <exception cref="InvalidOperationException">Thrown when the text would be longer than a string can be.</exception>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void Append(char value)
	{
		if (_length == _buffer.Span.Length)
		{
			this.Grow();
		}

		unsafe
		{
			// SAFETY: _length is never negative, and it is less than the capacity now: it never exceeds it, and Grow made room
			// if they were equal.
			_buffer.Span.Ref(_length++) = value;
		}
	}

	/// <summary>
	/// Appends characters.
	/// </summary>
	/// <param name="value">The characters, which can be a part of the text of this builder.</param>
	/// <exception cref="InvalidOperationException">Thrown when the text would be longer than a string can be.</exception>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void Append(scoped ReadOnlySpan<char> value)
	{
		if (value.IsEmpty)
		{
			return;
		}

		// The free space is compared with the length, because the sum of both lengths could overflow.
		if ((uint)value.Length <= (uint)(_buffer.Span.Length - _length))
		{
			// The slice has the length of value, so the JIT removes the check that CopyTo makes.
			// SAFETY: _length never exceeds the capacity, and the check above leaves room for value.Length characters after it.
			value.CopyTo(unsafe(_buffer.Span.UnsafeSlice(_length, value.Length)));
			_length += value.Length;
		}
		else
		{
			// Passing value itself would need a copy of the span on the stack, which every call would have to clear first.
			unsafe
			{
				// SAFETY: value isn't empty, so it has a first character, and it has value.Length characters from there.
				this.GrowAndAppend(in value.Ref(), value.Length);
			}
		}
	}

	/// <summary>
	/// Gets the text without creating a string.
	/// </summary>
	/// <returns>The text, which is only valid until the next append or until the builder is disposed.</returns>
	public readonly ReadOnlySpan<char> AsSpan()
	{
		// SAFETY: _length is never negative and never exceeds the capacity.
		return unsafe(_buffer.Span.UnsafeSlice(0, _length));
	}

	/// <summary>
	/// Removes all characters, and keeps the buffer for the next text.
	/// </summary>
	public void Clear()
	{
		_length = 0;
	}

	/// <summary>
	/// Returns the array to the pool if there is one, and leaves this instance empty.
	/// </summary>
	/// <remarks>
	/// Disposing the same variable again does nothing. Disposing a copy of it can return the array a second time.
	/// </remarks>
	public void Dispose()
	{
		_buffer.Dispose();
		_length = 0;
	}

	/// <summary>
	/// Creates a string from the text.
	/// </summary>
	/// <remarks>
	/// The builder doesn't change, so it can continue with the same text, or with another one after <see cref="Clear"/>.
	/// </remarks>
	/// <returns>The string, or <see cref="string.Empty"/> if there is no text.</returns>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public override readonly string ToString()
	{
		string result = string.Empty;
		if (_length > 0)
		{
			result = FastAllocateString(null, _length);

			// SAFETY: The string was created with exactly _length characters, so the span covers all of them and nothing else.
			// Writing to it is valid, because nothing else refers to the string yet.
			this.AsSpan().CopyTo(unsafe(MemoryMarshal.CreateSpan(ref Unsafe.AsRef(in result.GetPinnableReference()), _length)));
		}

		return result;

		// Safe, because the runtime checks the length, and the result is an ordinary string of zeros. Only writing to it needs
		// an unsafe context.
		[UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = nameof(FastAllocateString))]
		static extern safe string FastAllocateString([AllowNull] string type, nint length);
	}

	/// <summary>
	/// Removes the end of the text.
	/// </summary>
	/// <param name="length">The number of characters to keep.</param>
	/// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="length"/> is negative or greater than
	/// <see cref="Length"/>.</exception>
	public void Truncate(int length)
	{
		// A negative length is a large unsigned one.
		ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)length, (uint)_length, nameof(length));
		_length = length;
	}

	/// <summary>
	/// Moves the text to a larger buffer, which has room for at least one more character.
	/// </summary>
	/// <exception cref="InvalidOperationException">Thrown when the text would be longer than a string can be.</exception>
	[MethodImpl(MethodImplOptions.NoInlining)]
	private void Grow()
	{
		RentedBuffer<char> larger = this.CopyToLarger(1);
		_buffer.Dispose();
		_buffer = larger;
	}

	/// <summary>
	/// Moves the text to a larger buffer, and appends characters that didn't fit in the current one.
	/// </summary>
	/// <remarks>
	/// The current array is only returned after the characters were copied, because they can be in that array.
	/// </remarks>
	/// <safety>
	/// The caller has to guarantee that <paramref name="first"/> refers to the first of at least <paramref name="length"/>
	/// characters, and that <paramref name="length"/> isn't negative.
	/// </safety>
	/// <param name="first">The first character to append.</param>
	/// <param name="length">The number of characters to append.</param>
	/// <exception cref="InvalidOperationException">Thrown when the text would be longer than a string can be.</exception>
	[MethodImpl(MethodImplOptions.NoInlining)]
	private unsafe void GrowAndAppend(scoped ref readonly char first, int length)
	{
		RentedBuffer<char> larger = this.CopyToLarger((uint)length);
		unsafe
		{
			// SAFETY: The caller guarantees length characters from first. CopyToLarger leaves room for as many after _length.
			MemoryMarshal.CreateReadOnlySpan(in first, length).CopyTo(larger.Span.UnsafeSlice(_length, length));
		}

		_buffer.Dispose();
		_buffer = larger;
		_length += length;
	}

	/// <summary>
	/// Copies the text to a new, larger buffer.
	/// </summary>
	/// <remarks>
	/// The capacity doubles. If the text would then already fill 80% of what was added, it becomes four times as large, so that
	/// the text doesn't have to move again right away.
	/// </remarks>
	/// <param name="additional">The number of characters that have to fit after the text.</param>
	/// <returns>The new buffer, which the caller owns. The current one is still in use.</returns>
	/// <exception cref="InvalidOperationException">Thrown when the text would be longer than a string can be.</exception>
	private readonly RentedBuffer<char> CopyToLarger(uint additional)
	{
		// None of these can overflow, because they start from values of 32 bits.
		ulong current = (uint)_buffer.Span.Length;
		ulong required = (uint)_length + (ulong)additional;
		if (required > MAX_CAPACITY)
		{
			throw new InvalidOperationException("The text would be longer than a string can be.");
		}

		ulong doubled = current * 2;
		ulong capacity = doubled;
		if (required >= doubled)
		{
			capacity = required;
		}
		else if (required >= current + (((current * 4) + 4) / 5))
		{
			capacity = doubled * 2;
		}

		RentedBuffer<char> larger = Rent((uint)Math.Min(capacity, MAX_CAPACITY));

		// SAFETY: The new capacity is at least required, which is at least _length.
		this.AsSpan().CopyTo(unsafe(larger.Span.UnsafeSlice(0, _length)));

		return larger;
	}

	/// <summary>
	/// Rents a buffer whose capacity is a power of two.
	/// </summary>
	/// <remarks>
	/// The arrays of the pool have such lengths, so the buffer covers the whole array and nothing of it is wasted.
	/// </remarks>
	/// <param name="capacity">The number of characters that have to fit, which is at most <see cref="MAX_CAPACITY"/>.</param>
	/// <returns>The buffer, which the caller owns.</returns>
	private static RentedBuffer<char> Rent(uint capacity)
	{
		return new RentedBuffer<char>((int)BitOperations.RoundUpToPowerOf2(Math.Max(capacity, MIN_RENTED_CAPACITY)));
	}
}
