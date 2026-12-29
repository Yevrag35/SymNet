using Shapes;

namespace Rendering;

public sealed partial class Canvas
{
	private readonly List<IShape> _shapes = [];

	public void Add(IShape shape) => _shapes.Add(shape);

	public sealed class Layer<TShape>
		where TShape : IShape
	{
		public TShape? Top { get; set; }
	}
}
