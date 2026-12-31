namespace Members;

public interface IResettable<T>
	where T : IResettable<T>
{
	event Action Done;

	int Remaining { get; }

	T this[int index] { get; }

	void Reset();

	static abstract T operator *(T left, T right);

	static abstract explicit operator long(T value);
}

// Implements every member explicitly, so that each name contains that of the interface.
public class Timer : IResettable<Timer>
{
	event Action IResettable<Timer>.Done
	{
		add { }
		remove { }
	}

	int IResettable<Timer>.Remaining => 0;

	Timer IResettable<Timer>.this[int index] => this;

	void IResettable<Timer>.Reset()
	{
	}

	static Timer IResettable<Timer>.operator *(Timer left, Timer right) => left;

	static explicit IResettable<Timer>.operator long(Timer value) => 0;
}
