using Shapes;

namespace Rendering;

public static class ShapeExtensions
{
	extension(IShape shape)
	{
		public bool IsEmpty => shape.Area == 0;

		public double Scale(double factor) => shape.Area * factor;
	}

	public static double Half(double area) => area / 2;

	extension(Canvas canvas)
	{
		public bool HasArea => canvas.TotalArea() > 0;
	}
}
