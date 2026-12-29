using Shapes;

namespace Rendering;

// Implements IShape only through its base class, which another project declares.
public sealed class LabeledCircle : Circle
{
	public LabeledCircle(double radius, string label)
		: base(radius)
	{
		this.Label = label;
	}

	public string Label { get; }
}
