#if NET11_0_OR_GREATER
namespace Shapes;

// Exists for only one of the two target frameworks.
public sealed class Hexagon : IShape
{
	public double Area => 2.598;

	public string Describe() => "A hexagon.";
}
#endif
