namespace SymNet.Analysis;

/// <summary>
/// Represents a sequence of values that only needs a list once it has more than one of them.
/// </summary>
/// <remarks>
/// <para>
/// Use it for a sequence that is built many times and is usually empty or has a single value, because neither of those
/// allocates anything. The <see langword="default"/> instance is empty.
/// </para>
/// <para>
/// From the second value on, copies of an instance share its list, so a value that is added through one of them can also
/// appear in the others. Keep only the instance that <see cref="Add"/> returned last.
/// </para>
/// <para>
/// An instance isn't safe to use from several threads while one of them adds values.
/// </para>
/// </remarks>
/// <typeparam name="T">The type of the values.</typeparam>
internal readonly struct OneOrListOf<T>
	where T : class
{
	private const int INITIAL_CAPACITY = 4;

	private readonly List<T>? _list;
	private readonly T? _one;

	/// <summary>
	/// Gets the number of values.
	/// </summary>
	/// <value>The number of values, which is zero for the <see langword="default"/> instance.</value>
	public int Count => _list?.Count ?? (_one is null ? 0 : 1);

	/// <summary>
	/// Initializes a new <see cref="OneOrListOf{T}"/> instance with a single value.
	/// </summary>
	/// <param name="one">The value.</param>
	private OneOrListOf(T one)
	{
		_one = one;
	}

	/// <summary>
	/// Initializes a new <see cref="OneOrListOf{T}"/> instance with the values of a list.
	/// </summary>
	/// <param name="list">The list, which the instance uses without copying it.</param>
	private OneOrListOf(List<T> list)
	{
		_list = list;
	}

	/// <summary>
	/// Adds a value to the end of the sequence.
	/// </summary>
	/// <param name="item">The value.</param>
	/// <returns>The sequence with the value. This instance doesn't have it if it was empty or had a single value.</returns>
	/// <exception cref="ArgumentNullException">Thrown when <paramref name="item"/> is null.</exception>
	public OneOrListOf<T> Add(T item)
	{
		ArgumentNullException.ThrowIfNull(item);
		if (_list is not null)
		{
			_list.Add(item);

			return this;
		}

		return _one is null
			? new OneOrListOf<T>(item)
			: new OneOrListOf<T>(new List<T>(INITIAL_CAPACITY) { _one, item });
	}

	/// <summary>
	/// Gets an enumerator for the values, in the order that they were added in.
	/// </summary>
	/// <returns>The enumerator, which leaves out values that are added after this call.</returns>
	public Enumerator GetEnumerator()
	{
		return new Enumerator(this);
	}

	/// <summary>
	/// Represents a position in a <see cref="OneOrListOf{T}"/>, for use in a <see langword="foreach"/> statement.
	/// </summary>
	public struct Enumerator
	{
		private readonly int _count;
		private readonly OneOrListOf<T> _values;
		private int _index;

		/// <summary>
		/// Gets the value at the current position.
		/// </summary>
		/// <value>The value, which is only meaningful after <see cref="MoveNext"/> returned <see langword="true"/>.</value>
		public readonly T Current => _values._list is null ? _values._one! : _values._list[_index];

		/// <summary>
		/// Initializes a new <see cref="Enumerator"/> instance that is in front of the first value.
		/// </summary>
		/// <param name="values">The values.</param>
		internal Enumerator(OneOrListOf<T> values)
		{
			_count = values.Count;
			_index = -1;
			_values = values;
		}

		/// <summary>
		/// Moves to the next value.
		/// </summary>
		/// <returns>
		/// <see langword="true"/> if there is one; otherwise, <see langword="false"/>.
		/// </returns>
		public bool MoveNext()
		{
			return ++_index < _count;
		}
	}
}
