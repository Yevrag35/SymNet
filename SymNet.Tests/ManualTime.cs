namespace SymNet.Tests;

/// <summary>
/// Represents a clock that only moves when a test says so.
/// </summary>
internal sealed class ManualTime : TimeProvider
{
	private long _ticks;

	public override long TimestampFrequency => TimeSpan.TicksPerSecond;

	public void Advance(TimeSpan time)
	{
		_ = Interlocked.Add(ref _ticks, time.Ticks);
	}

	public override long GetTimestamp()
	{
		return Interlocked.Read(ref _ticks);
	}
}
