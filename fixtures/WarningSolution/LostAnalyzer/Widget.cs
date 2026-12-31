namespace LostAnalyzer;

public interface IPart
{
	void Attach(IPart other);
}

public sealed class Widget : IPart
{
	public void Attach(IPart other)
	{
		other.Attach(this);
	}
}
