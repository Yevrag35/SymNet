namespace Rendering;

public readonly record struct Size(double Width, double Height)
{
	public const double Unit = 1;

	public static Size operator +(Size left, Size right)
	{
		return new Size(left.Width + right.Width, left.Height + right.Height);
	}
}
