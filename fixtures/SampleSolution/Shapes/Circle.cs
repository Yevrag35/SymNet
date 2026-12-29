namespace Shapes;

public class Circle : IShape
{
	private readonly double _radius;

	public Circle(double radius)
	{
		_radius = radius;
	}

	public event EventHandler? Resized;

	public double Area => Math.PI * _radius * _radius;

	public string Describe() => $"A circle with an area of {this.Area}.";

	public string Describe(string prefix) => prefix + this.Describe();

	public void Resize() => this.Resized?.Invoke(this, EventArgs.Empty);
}
