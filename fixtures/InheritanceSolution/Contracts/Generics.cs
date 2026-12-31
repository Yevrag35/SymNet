namespace Contracts;

public class Base<T>
{
	public class Part
	{
	}

	// Its base is a type inside the same generic type, which has no type parameters of its own.
	public class SparePart : Part
	{
	}
}

// Only the number of type parameters tells this apart from the class above.
public class Base
{
}

public class Plain : Base
{
}

public class Derived<T> : Base<T>
{
}

public class Specialized : Base<int>
{
}

public class FurtherDerived : Derived<string>
{
}

// The type argument is a constructed form of the same class.
public class Nested<T> : Base<Base<T>>
{
}

public class IntPart : Base<int>.Part
{
}
