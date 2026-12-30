namespace Rendering;

// Declares each kind of partial member. The other file implements all of them except the last.
public sealed partial class Gauge
{
	public partial Gauge(double limit);

	public partial event EventHandler? Emptied;

	public partial double Level { get; set; }

	public partial bool IsFull();

	// Needs no implementation, because it is private and returns nothing.
	partial void OnLevelChanged();
}
