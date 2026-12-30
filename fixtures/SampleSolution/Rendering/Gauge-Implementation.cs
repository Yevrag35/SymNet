namespace Rendering;

public sealed partial class Gauge
{
	private readonly double _limit;

	public partial Gauge(double limit)
	{
		_limit = limit;
	}

	public partial event EventHandler? Emptied
	{
		add { }
		remove { }
	}

	public partial double Level
	{
		get;
		set
		{
			field = value;
			this.OnLevelChanged();
		}
	}

	public partial bool IsFull() => this.Level >= _limit;
}
