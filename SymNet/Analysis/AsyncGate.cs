namespace SymNet.Analysis;

/// <summary>
/// Represents a lock that lets one caller in at a time, and that asynchronous code can hold while it waits for something else.
/// </summary>
/// <remarks>
/// <para>
/// A caller that got in owns the gate until it calls <see cref="Exit"/>, which it has to do exactly once. It can do that on any
/// thread. The gate can't tell who calls, so nothing detects a caller that leaves in place of another one. It isn't reentrant
/// either: a caller that enters twice waits for itself.
/// </para>
/// <para>
/// Callers get in strictly in the order that they arrived. A caller that leaves hands the gate to the next one directly, so
/// nobody can overtake those who wait.
/// </para>
/// <para>
/// All members are thread-safe. Everything that an owner did before it left is visible to the next one. Neither leaving nor
/// canceling runs the code of a caller that was waiting: that always continues later, outside of the call.
/// </para>
/// <para>
/// There is nothing to dispose, so callers that are still inside during shutdown can leave as usual.
/// </para>
/// </remarks>
internal sealed class AsyncGate
{
	// These rules keep the gate correct. Each change of the code below has to preserve them:
	//
	// 1. While somebody is in the queue, the state is CONTENDED. An owner that can leave without the lock has therefore
	//    nobody to let in, and a gate that is FREE has an empty queue.
	// 2. The state only changes to or from CONTENDED under the lock. Without it, it only changes between FREE and HELD.
	// 3. A gate that is handed over never becomes FREE in between. It belongs to the next caller from the moment that its
	//    waiter leaves the queue, even if that caller's code only continues later.
	// 4. A waiter leaves the queue once, under the lock, and whoever takes it out is the only one that completes it. That
	//    decides between an owner that leaves and a cancellation at the same time.
	// 5. A waiter is completed after the lock was released, and whatever can throw while a caller starts to wait comes before
	//    its waiter is in the queue.

	// Nobody is inside, and nobody waits.
	private const int FREE = 0;

	// Somebody is inside, and nobody waits.
	private const int HELD = 1;

	// Somebody is inside, and others can be waiting. The queue can also be empty, after everyone in it was canceled.
	private const int CONTENDED = 2;

	private static readonly Action<object?, CancellationToken> s_cancel = Cancel;

	private readonly Lock _lock = new();
	private int _state;

	// The ends of the queue, which is only used under the lock.
	private Waiter? _first;
	private Waiter? _last;

	/// <summary>
	/// Enters the gate, after everyone who came before has left it.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The caller owns the gate if the task completes successfully, and doesn't if it is canceled. A cancellation that comes
	/// after the gate was handed to the caller changes nothing, even if the caller's code hasn't continued yet.
	/// </para>
	/// <para>
	/// A canceled caller leaves the queue before the call that cancels its token returns. A caller that loses track of the task
	/// can still become the owner, and then nobody else gets in.
	/// </para>
	/// <para>
	/// This only allocates if the caller has to wait, or is canceled.
	/// </para>
	/// </remarks>
	/// <param name="cancellationToken">The token that cancels waiting. If it is already canceled, the caller never gets in.</param>
	/// <returns>The task that completes when the caller is inside.</returns>
	/// <exception cref="OperationCanceledException">Thrown when waiting is canceled.</exception>
	public Task EnterAsync(CancellationToken cancellationToken)
	{
		if (cancellationToken.IsCancellationRequested)
		{
			return Task.FromCanceled(cancellationToken);
		}

		return Interlocked.CompareExchange(ref _state, HELD, FREE) == FREE
			? Task.CompletedTask
			: this.WaitAsync(cancellationToken);
	}

	/// <summary>
	/// Leaves the gate, and lets in the caller that has waited longest.
	/// </summary>
	/// <exception cref="SynchronizationLockException">Thrown when nobody is inside.</exception>
	public void Exit()
	{
		if (Interlocked.CompareExchange(ref _state, FREE, HELD) != HELD)
		{
			this.HandOver();
		}
	}

	/// <summary>
	/// Takes a caller whose token was canceled out of the queue, unless it got in first.
	/// </summary>
	/// <param name="state">The caller's <see cref="Waiter"/>.</param>
	/// <param name="cancellationToken">The token.</param>
	private static void Cancel(object? state, CancellationToken cancellationToken)
	{
		Waiter waiter = (Waiter)state!;
		AsyncGate gate = waiter.Gate;
		lock (gate._lock)
		{
			if (!waiter.IsQueued)
			{
				return;
			}

			gate.Dequeue(waiter);
		}

		waiter.SetCanceled(cancellationToken);
	}

	/// <summary>
	/// Takes a waiter out of the queue.
	/// </summary>
	/// <remarks>
	/// The caller has to hold the lock, and has to complete the waiter after releasing it.
	/// </remarks>
	/// <param name="waiter">The waiter, which has to be in the queue.</param>
	private void Dequeue(Waiter waiter)
	{
		Debug.Assert(_lock.IsHeldByCurrentThread && waiter.IsQueued);
		if (waiter.Previous is null)
		{
			_first = waiter.Next;
		}
		else
		{
			waiter.Previous.Next = waiter.Next;
		}

		if (waiter.Next is null)
		{
			_last = waiter.Previous;
		}
		else
		{
			waiter.Next.Previous = waiter.Previous;
		}

		waiter.Next = null;
		waiter.Previous = null;
		waiter.IsQueued = false;
	}

	/// <summary>
	/// Hands the gate to the first caller in the queue, or frees it if there is none.
	/// </summary>
	/// <exception cref="SynchronizationLockException">Thrown when nobody is inside.</exception>
	private void HandOver()
	{
		Waiter? next;
		lock (_lock)
		{
			if (_state == FREE)
			{
				throw new SynchronizationLockException("Nobody has entered the gate.");
			}

			next = _first;
			if (next is null)
			{
				Volatile.Write(ref _state, FREE);

				return;
			}

			this.Dequeue(next);
			if (_first is null)
			{
				_state = HELD;
			}
		}

		// Otherwise, a token that lives longer than the call would keep the waiter in memory. It doesn't matter if Cancel is
		// already running, because it finds that the waiter has left the queue.
		_ = next.Registration.Unregister();
		next.SetResult();
	}

	/// <summary>
	/// Enters the gate if it has become free, or puts the caller at the end of the queue.
	/// </summary>
	/// <param name="cancellationToken">The token that cancels waiting.</param>
	/// <returns>The task that completes when the caller is inside.</returns>
	private Task WaitAsync(CancellationToken cancellationToken)
	{
		lock (_lock)
		{
			// Whoever is inside now has to take the lock to leave, and so can't miss this caller.
			if (Interlocked.Exchange(ref _state, CONTENDED) == FREE)
			{
				_state = HELD;

				return Task.CompletedTask;
			}

			// If the token is canceled by now, registering can call Cancel at once, which finds nothing in the queue to take out.
			// That is why the token is checked again. If it is canceled after that, Cancel waits for the lock, and then finds the
			// waiter.
			Waiter waiter = new(this);
			waiter.Registration = cancellationToken.UnsafeRegister(s_cancel, waiter);
			if (cancellationToken.IsCancellationRequested)
			{
				return Task.FromCanceled(cancellationToken);
			}

			waiter.Previous = _last;
			if (_last is null)
			{
				_first = waiter;
			}
			else
			{
				_last.Next = waiter;
			}

			_last = waiter;
			waiter.IsQueued = true;

			return waiter.Task;
		}
	}

	/// <summary>
	/// Represents a caller that waits, and the source of the task that it awaits.
	/// </summary>
	private sealed class Waiter : TaskCompletionSource
	{
		/// <summary>
		/// Initializes a new <see cref="Waiter"/> instance for a gate.
		/// </summary>
		/// <param name="gate">The gate.</param>
		public Waiter(AsyncGate gate)
			: base(TaskCreationOptions.RunContinuationsAsynchronously)
		{
			this.Gate = gate;
		}

		/// <summary>
		/// Gets the gate that the waiter belongs to.
		/// </summary>
		/// <value>The gate.</value>
		public AsyncGate Gate { get; }

		/// <summary>
		/// Gets or sets a value that indicates whether the waiter is in the queue, and so nobody has decided how it completes.
		/// </summary>
		/// <value><see langword="true"/> if it is in the queue; otherwise, <see langword="false"/>.</value>
		public bool IsQueued { get; set; }

		/// <summary>
		/// Gets or sets the next waiter in the queue.
		/// </summary>
		/// <value>The next waiter, or <see langword="null"/> if this is the last one or isn't in the queue.</value>
		public Waiter? Next { get; set; }

		/// <summary>
		/// Gets or sets the previous waiter in the queue.
		/// </summary>
		/// <value>The previous waiter, or <see langword="null"/> if this is the first one or isn't in the queue.</value>
		public Waiter? Previous { get; set; }

		/// <summary>
		/// Gets or sets what connects the waiter to its caller's token.
		/// </summary>
		/// <value>The registration, which is the default value if the token can't be canceled.</value>
		public CancellationTokenRegistration Registration { get; set; }
	}
}
