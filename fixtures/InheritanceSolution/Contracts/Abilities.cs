namespace Contracts;

public interface IAbility
{
	// Implements the interface around it.
	public sealed class None : IAbility
	{
	}
}

public interface ISpell : IAbility
{
}

public interface IEffect<T> : IAbility
{
}

// Only the number of type parameters tells this apart from the interface above.
public interface IEffect
{
}

public class Rune<T>
{
	// It has no type parameters of its own, but still has a constructed form for each of those around it.
	public interface IGlyph
	{
	}
}

public class Blessing : IEffect
{
}

public class IntGlyph : Rune<int>.IGlyph
{
}

public class NestedGlyph<T> : Rune<Rune<T>>.IGlyph
{
}

public interface IPower
{
}

public interface IAura : IPower
{
}

// Nothing names the first interface itself, except for the interface that extends it.
public class Halo : IAura
{
}
