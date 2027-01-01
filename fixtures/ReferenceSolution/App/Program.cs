// The compiler puts these statements in a method whose name can't be written in source.
Console.WriteLine((int)new Level(3));

public readonly record struct Level(int Value)
{
	public static explicit operator int(Level level) => level.Value;
}
