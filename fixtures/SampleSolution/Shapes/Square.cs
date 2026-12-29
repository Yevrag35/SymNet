namespace Shapes;

// Implements IShape for only one of the two target frameworks.
public class Square
#if NET11_0_OR_GREATER
	: IShape
#endif
{
	public double Area => 1;

	public string Describe() => "A square.";
}
