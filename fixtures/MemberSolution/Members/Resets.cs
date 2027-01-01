namespace Members;

// These types have nothing in common except the name of a member.
public class Alarm<T>
{
	public event Action? Reset;

	public class Part
	{
		public bool Reset { get; set; }
	}
}

public enum Command
{
	Start,
	Reset,
}

public delegate void ResetHandler(int reset);

public record Reading(int Reset);

public static class ResetExtensions
{
	extension(Counter counter)
	{
		public bool IsReset => true;

		public void Reset(string reason)
		{
		}
	}

	extension<T>(List<T> list)
	{
		public void Reset(string reason)
		{
		}

		public static List<T> operator -(List<T> left, List<T> right) => left;
	}

	public static void Reset(this Timer timer)
	{
	}
}
