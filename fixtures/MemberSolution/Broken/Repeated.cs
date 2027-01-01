namespace Broken;

// Doesn't compile, because it declares the same method twice.
public class Repeated
{
	public void Twice() => this.Twice();

	public void Twice()
	{
	}
}
