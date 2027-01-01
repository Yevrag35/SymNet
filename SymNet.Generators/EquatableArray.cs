using System;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace SymNet.Generators;

/// <summary>
/// Represents an array that is equal to another one with the same items in the same order.
/// </summary>
/// <remarks>
/// The compiler only skips work when the input of a step is equal to that of the run before. An
/// <see cref="ImmutableArray{T}"/> is only equal to itself, so a model with one would never be.
/// </remarks>
/// <typeparam name="T">The type of the items.</typeparam>
internal readonly struct EquatableArray<T> : IEquatable<EquatableArray<T>>
	where T : IEquatable<T>?
{
	private readonly ImmutableArray<T> _items;

	/// <summary>
	/// Gets the items.
	/// </summary>
	/// <value>The items, which are empty for the <see langword="default"/> instance.</value>
	public ImmutableArray<T> Items => _items.IsDefault ? [] : _items;

	/// <summary>
	/// Initializes a new <see cref="EquatableArray{T}"/> instance with the specified items.
	/// </summary>
	/// <param name="items">The items.</param>
	public EquatableArray(ImmutableArray<T> items)
	{
		_items = items;
	}

	/// <inheritdoc/>
	public bool Equals(EquatableArray<T> other)
	{
		ImmutableArray<T> items = this.Items;
		ImmutableArray<T> otherItems = other.Items;
		if (items.Length != otherItems.Length)
		{
			return false;
		}

		for (int i = 0; i < items.Length; i++)
		{
			if (!EqualityComparer<T>.Default.Equals(items[i], otherItems[i]))
			{
				return false;
			}
		}

		return true;
	}

	/// <inheritdoc/>
	public override bool Equals(object? obj)
	{
		return obj is EquatableArray<T> other && this.Equals(other);
	}

	/// <inheritdoc/>
	public override int GetHashCode()
	{
		int hash = 17;
		foreach (T item in this.Items)
		{
			hash = unchecked((hash * 31) + (item?.GetHashCode() ?? 0));
		}

		return hash;
	}
}
