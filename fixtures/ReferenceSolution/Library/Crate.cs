using System.Collections;

namespace Library;

// Declares members that Roslyn can't find by their documentation IDs.
public class Crate<T> : IComparable<Crate<T>>, IEnumerable
{
	public string Item => "";

	int IComparable<Crate<T>>.CompareTo(Crate<T>? other) => 0;

	IEnumerator IEnumerable.GetEnumerator() => Array.Empty<T>().GetEnumerator();
}
