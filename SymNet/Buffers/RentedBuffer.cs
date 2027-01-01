namespace SymNet.Buffers;

/// <summary>
/// Represents a temporary buffer for synchronous code, which is on the stack if it is small and comes from the shared pool
/// if it isn't.
/// </summary>
/// <remarks>
/// <para>
/// The caller decides between the two, because memory on the stack has to belong to the caller's method. If it can be on the
/// stack, as in the example, the compiler rejects code that lets the span leave the method. It can't do that for a buffer
/// that always comes from the pool, unless the variable is declared as <see langword="scoped"/>.
/// </para>
/// <para>
/// A buffer has exactly one owner, which is the variable that it was created in. Create it in a <see langword="using"/>
/// declaration, and give other code the <see cref="Span"/>. A copy of the owner shares the array, but doesn't find out when
/// the array is returned. Disposing both returns it twice, and the pool can then lend the same array to two users at once.
/// </para>
/// <para>
/// A rented array still contains what its previous user left in it. The span is only valid until the owner is disposed.
/// </para>
/// </remarks>
/// <typeparam name="T">The type of the elements.</typeparam>
/// <example>
/// <code>
/// using RentedBuffer&lt;char&gt; buffer = length &lt;= MAX_STACKALLOC ? new(stackalloc char[length]) : new(length);
/// </code>
/// </example>
internal ref struct RentedBuffer<T> : IDisposable
{
	private T[]? _rented;
	private Span<T> _span;

	/// <summary>
	/// Gets the buffer, without the additional elements that a rented array can have.
	/// </summary>
	/// <value>The requested number of elements, or an empty span if this instance is disposed or the <see langword="default"/>.</value>
	public readonly Span<T> Span => _span;

	/// <summary>
	/// Initializes a new <see cref="RentedBuffer{T}"/> instance that uses the caller's own memory.
	/// </summary>
	/// <param name="storage">The memory, usually from the stack. Disposing the buffer doesn't change it.</param>
	public RentedBuffer(Span<T> storage)
	{
		_span = storage;
	}

	/// <summary>
	/// Initializes a new <see cref="RentedBuffer{T}"/> instance that owns an array from the shared pool.
	/// </summary>
	/// <param name="length">The number of elements.</param>
	/// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="length"/> is negative.</exception>
	public RentedBuffer(int length)
	{
		_rented = ArrayPool<T>.Shared.Rent(length);
		_span = _rented.AsSpan(0, length);
	}

	/// <summary>
	/// Returns the array to the pool if there is one, and leaves this instance empty.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Disposing the same variable again does nothing. Disposing a copy of it returns the array a second time.
	/// </para>
	/// <para>
	/// A rented array is cleared first if its elements are or contain references, because the pool would otherwise keep what
	/// they refer to in memory. Other elements stay as they are.
	/// </para>
	/// </remarks>
	public void Dispose()
	{
		T[]? rented = _rented;
		this = default;
		if (rented is not null)
		{
			ArrayPool<T>.Shared.Return(rented, clearArray: RuntimeHelpers.IsReferenceOrContainsReferences<T>());
		}
	}
}
