namespace SymNet.Benchmarks;

/// <summary>
/// Represents a clock that only moves when the benchmark says so, which decides whether a query needs a check.
/// </summary>
internal sealed class ManualTime : TimeProvider
{
	private long _ticks;

	/// <inheritdoc/>
	public override long TimestampFrequency => TimeSpan.TicksPerSecond;

	/// <summary>
	/// Moves the clock.
	/// </summary>
	/// <param name="time">How far to move it.</param>
	public void Advance(TimeSpan time)
	{
		_ticks += time.Ticks;
	}

	/// <inheritdoc/>
	public override long GetTimestamp()
	{
		return _ticks;
	}
}
