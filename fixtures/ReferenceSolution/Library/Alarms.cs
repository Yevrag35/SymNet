namespace Library;

public interface IAlarm
{
	void Ring();
}

public class Bell : IAlarm, IDisposable
{
	public Bell()
	{
	}

	public Bell(int volume)
		: this()
	{
		this.Volume = volume;
	}

	public int Volume { get; set; }

	public virtual void Ring()
	{
	}

	public void Dispose()
	{
	}

	public override string ToString() => "A bell.";

	public static Bell operator +(Bell left, Bell right) => left;
}

public class Siren : Bell
{
	public override void Ring() => base.Ring();

	public override string ToString() => "A siren.";
}

public class Gong : IAlarm
{
	void IAlarm.Ring()
	{
	}
}

// Its method has the same name as those above, but isn't related to them.
public class Phone
{
	public void Ring()
	{
	}
}

public static class BellExtensions
{
	extension(Bell bell)
	{
		public void RingTwice()
		{
			bell.Ring();
			bell.Ring();
		}
	}
}

[AttributeUsage(AttributeTargets.All)]
public sealed class LoudAttribute : Attribute
{
}

// Overrides a member of .NET that implements an interface of .NET.
public class Tape : Stream
{
	public override bool CanRead => true;

	public override bool CanSeek => false;

	public override bool CanWrite => false;

	public override long Length => 0;

	public override long Position { get; set; }

	public override ValueTask DisposeAsync() => base.DisposeAsync();

	public override void Flush()
	{
	}

	public override int Read(byte[] buffer, int offset, int count) => 0;

	public override long Seek(long offset, SeekOrigin origin) => 0;

	public override void SetLength(long value)
	{
	}

	public override void Write(byte[] buffer, int offset, int count)
	{
	}
}
