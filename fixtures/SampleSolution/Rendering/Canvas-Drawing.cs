namespace Rendering;

public sealed partial class Canvas
{
	public double TotalArea() => _shapes.Sum(shape => shape.Area);
}
