namespace SymNet.Buffers;

/// <summary>
/// Represents an array from the shared pool that one variable owns, for a buffer that has to be an array or that code uses
/// across an <see langword="await"/>.
/// </summary>
/// <remarks>
/// <para>
/// The owner is a value, so owning a buffer never allocates anything. Only the pool does, when it has no array to lend.
/// The array still contains what its previous user left in it.
/// </para>
/// <para>
/// A buffer has exactly one owner, which is the variable that it was created in. Create it in a <see langword="using"/>
/// declaration, and give other code the <see cref="Span"/>, the <see cref="Memory"/>, or the <see cref="Array"/>. A copy of
/// the owner shares the array, but doesn't find out when the array is returned. Disposing both returns it twice, and the pool
/// can then lend the same array to two users at once.
/// </para>
/// <para>
/// Some copies are easy to miss. Calling <see cref="Dispose"/> on a <see langword="readonly"/> field or an
/// <see langword="in"/> parameter disposes a hidden copy, and so does calling it after a conversion to
/// <see cref="IDisposable"/>, which also allocates. Keep a buffer that has to be a field in one that isn't
/// <see langword="readonly"/>, and pass the owner to another method only by <see langword="ref"/>.
/// </para>
/// <para>
/// The array, and every span and memory over it, is only valid until the owner is disposed. An instance isn't safe to use
/// from several threads while one of them disposes it.
/// </para>
/// </remarks>
/// <typeparam name="T">The type of the elements.</typeparam>
internal struct PooledBuffer<T> : IDisposable
{
	private T[]? _array;
	private int _length;

	/// <summary>
	/// Gets the rented array, for an API that doesn't accept a span or a memory.
	/// </summary>
	/// <remarks>
	/// It can be longer than <see cref="Length"/>, so tell the API how many elements it may use. The owner returns the array,
	/// so nothing else may return it or keep it.
	/// </remarks>
	/// <value>The array, or an empty one if this instance is disposed or the <see langword="default"/>.</value>
	public readonly T[] Array => _array ?? [];

	/// <summary>
	/// Gets the number of elements that the buffer was requested with.
	/// </summary>
	/// <value>The number of elements, which is zero if this instance is disposed or the <see langword="default"/>.</value>
	public readonly int Length => _length;

	/// <summary>
	/// Gets the buffer as a memory, which can be used across an <see langword="await"/>.
	/// </summary>
	/// <value>The first <see cref="Length"/> elements of the array.</value>
	public readonly Memory<T> Memory => new(_array, 0, _length);

	/// <summary>
	/// Gets the buffer as a span.
	/// </summary>
	/// <value>The first <see cref="Length"/> elements of the array.</value>
	public readonly Span<T> Span => new(_array, 0, _length);

	/// <summary>
	/// Initializes a new <see cref="PooledBuffer{T}"/> instance that owns an array from the shared pool.
	/// </summary>
	/// <param name="length">The number of elements.</param>
	/// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="length"/> is negative.</exception>
	public PooledBuffer(int length)
	{
		_array = ArrayPool<T>.Shared.Rent(length);
		_length = length;
	}

	/// <summary>
	/// Returns the array to the pool, and leaves this instance empty.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Disposing the same variable again does nothing. Disposing a copy of it returns the array a second time.
	/// </para>
	/// <para>
	/// The array is cleared first if its elements are or contain references, because the pool would otherwise keep what they
	/// refer to in memory. Other elements stay as they are.
	/// </para>
	/// </remarks>
	public void Dispose()
	{
		T[]? array = _array;
		this = default;
		if (array is not null)
		{
			ArrayPool<T>.Shared.Return(array, clearArray: RuntimeHelpers.IsReferenceOrContainsReferences<T>());
		}
	}
}
