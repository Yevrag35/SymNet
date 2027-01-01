namespace SymNet.Buffers;

/// <summary>
/// Provides access to spans without bounds checks.
/// </summary>
/// <remarks>
/// <para>
/// Each member leaves its preconditions to the caller. Debug builds assert them, so a test that breaks one fails. Release
/// builds don't check anything, and then access memory outside the span.
/// </para>
/// <para>
/// What a member returns is as restricted as the span that it comes from. It is read-only for a
/// <see cref="ReadOnlySpan{T}"/>, and the compiler doesn't let it outlive memory on the stack. In an
/// <see langword="unsafe"/> block, the compiler only warns about the latter.
/// </para>
/// </remarks>
internal static class SpanMarshal
{
	/// <summary>
	/// Provides unchecked access to a <see cref="ReadOnlySpan{T}"/>, which stays read-only.
	/// </summary>
	/// <typeparam name="T">The type of the elements.</typeparam>
	/// <param name="source">The span.</param>
	extension<T>(ReadOnlySpan<T> source)
	{
		/// <summary>
		/// Gets a read-only reference to an element without checking the index.
		/// </summary>
		/// <safety>
		/// The caller has to guarantee that <c>0 &lt;= index &lt; source.Length</c>. An empty span has no such index, not even
		/// the default one.
		/// </safety>
		/// <param name="index">The index of the element.</param>
		/// <returns>The reference, which is valid for as long as the memory of <paramref name="source"/>.</returns>
		public unsafe ref readonly T Ref(int index = 0)
		{
			AssertIndex(index, source.Length);

			// SAFETY: The caller guarantees 0 <= index < source.Length, so the reference is to an element of source.
			return ref unsafe(Unsafe.Add(ref MemoryMarshal.GetReference(source), index));
		}

		/// <summary>
		/// Gets a part of the span without checking the range.
		/// </summary>
		/// <safety>
		/// The caller has to guarantee that <c>0 &lt;= start &lt;= source.Length</c> and
		/// <c>0 &lt;= length &lt;= source.Length - start</c>.
		/// </safety>
		/// <param name="start">The index of the first element.</param>
		/// <param name="length">The number of elements.</param>
		/// <returns>The part, which is valid for as long as the memory of <paramref name="source"/>.</returns>
		public unsafe ReadOnlySpan<T> UnsafeSlice(int start, int length)
		{
			AssertRange(start, length, source.Length);

			// SAFETY: The caller guarantees that start and length aren't negative, and that start + length <= source.Length, so
			// every element of the new span is an element of source.
			return unsafe(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref MemoryMarshal.GetReference(source), start), length));
		}
	}

	/// <summary>
	/// Provides unchecked access to a <see cref="Span{T}"/>.
	/// </summary>
	/// <typeparam name="T">The type of the elements.</typeparam>
	/// <param name="source">The span.</param>
	extension<T>(Span<T> source)
	{
		/// <summary>
		/// Gets a reference to an element without checking the index.
		/// </summary>
		/// <safety>
		/// The caller has to guarantee that <c>0 &lt;= index &lt; source.Length</c>. An empty span has no such index, not even
		/// the default one.
		/// </safety>
		/// <param name="index">The index of the element.</param>
		/// <returns>The reference, which is valid for as long as the memory of <paramref name="source"/>.</returns>
		public unsafe ref T Ref(int index = 0)
		{
			AssertIndex(index, source.Length);

			// SAFETY: The caller guarantees 0 <= index < source.Length, so the reference is to an element of source.
			return ref unsafe(Unsafe.Add(ref MemoryMarshal.GetReference(source), index));
		}

		/// <summary>
		/// Gets a part of the span without checking the range.
		/// </summary>
		/// <safety>
		/// The caller has to guarantee that <c>0 &lt;= start &lt;= source.Length</c> and
		/// <c>0 &lt;= length &lt;= source.Length - start</c>.
		/// </safety>
		/// <param name="start">The index of the first element.</param>
		/// <param name="length">The number of elements.</param>
		/// <returns>The part, which is valid for as long as the memory of <paramref name="source"/>.</returns>
		public unsafe Span<T> UnsafeSlice(int start, int length)
		{
			AssertRange(start, length, source.Length);

			// SAFETY: The caller guarantees that start and length aren't negative, and that start + length <= source.Length, so
			// every element of the new span is an element of source.
			return unsafe(MemoryMarshal.CreateSpan(ref Unsafe.Add(ref MemoryMarshal.GetReference(source), start), length));
		}
	}

	/// <summary>
	/// Asserts that an index is that of an element, in Debug builds only.
	/// </summary>
	/// <param name="index">The index.</param>
	/// <param name="count">The number of elements of the span.</param>
	[Conditional("DEBUG")]
	private static void AssertIndex(int index, int count)
	{
		Debug.Assert((uint)index < (uint)count, "The index is outside the span.");
	}

	/// <summary>
	/// Asserts that a range is inside a span, in Debug builds only.
	/// </summary>
	/// <remarks>
	/// It compares the length with what is left after the start, and not their sum with the number of elements. A negative
	/// length can make that sum look valid.
	/// </remarks>
	/// <param name="start">The start of the range.</param>
	/// <param name="length">The length of the range.</param>
	/// <param name="count">The number of elements of the span.</param>
	[Conditional("DEBUG")]
	private static void AssertRange(int start, int length, int count)
	{
		Debug.Assert((uint)start <= (uint)count, "The start is outside the span.");
		Debug.Assert((uint)length <= (uint)(count - start), "The length is negative, or the range ends outside the span.");
	}
}
