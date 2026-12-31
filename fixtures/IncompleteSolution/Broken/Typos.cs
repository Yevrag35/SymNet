namespace Broken;

public class Gauge
{
	public int Speed { get; set; }
}

// In each of the first three lines, the compiler sees a name start right after something that isn't part of it.
public class Typos
{
	public void Check()
	{
		_ = 2Speed;
		_ = "text"u8Speed;
		_ = \u12Speed;
		_ = MySpeed + My2Speed + SpeedSpeed + 3SpeedSpeed;
	}
}
