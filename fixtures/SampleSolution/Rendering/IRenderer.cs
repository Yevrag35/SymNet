using Shapes;

namespace Rendering;

public interface IRenderer<in TShape>
	where TShape : IShape
{
	void Render(TShape shape);
}

public sealed class CircleRenderer : IRenderer<Circle>
{
	void IRenderer<Circle>.Render(Circle shape)
	{
	}
}
