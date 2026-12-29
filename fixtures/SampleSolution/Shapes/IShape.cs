namespace Shapes;

public interface IShape
{
	double Area { get; }

#if NET11_0_OR_GREATER
	string Describe();
#endif
}
