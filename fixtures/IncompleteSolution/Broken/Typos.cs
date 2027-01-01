namespace Broken;

public class Gauge
{
	public int Speed { get; set; }

	// This name can overlap itself.
	public int u8u { get; set; }
}

// In each of the first four lines, the compiler sees a name start right after something that isn't part of it.
public class Typos
{
	public void Check()
	{
		_ = 2Speed;
		_ = "text"u8Speed;
		_ = \u12Speed;
		_ = "text"u8u8u;
		_ = MySpeed + My2Speed + SpeedSpeed + 3SpeedSpeed + u8u8u;
	}
}
