namespace Shapes;

public interface IShape
{
	int LegacyId { get; }
}

public sealed class Circle : IShape
{
	public int LegacyId { get; set; }
}
