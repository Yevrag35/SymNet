namespace Contracts;

file interface ISecret
{
	void Tell();
}

public class Safe : ISecret
{
	public virtual void Tell()
	{
	}
}
