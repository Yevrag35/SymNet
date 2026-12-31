namespace Twice;

public static class Names
{
	public const string Text = "text";
}

[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
public sealed class MarkerAttribute : Attribute
{
	public MarkerAttribute(string name)
	{
	}
}
