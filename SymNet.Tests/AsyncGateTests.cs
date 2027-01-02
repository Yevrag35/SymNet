using SymNet.Analysis;

namespace SymNet.Tests;

public sealed class AsyncGateTests
{
	// Long enough that it only runs out if something waits forever.
	private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

	private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Callers_get_in_one_at_a_time_in_the_order_that_they_arrived()
	{
		AsyncGate gate = new();

		// The gate has to work the same way after others have used it.
		for (int round = 0; round < 3; round++)
		{
			List<int> entered = [];
			Task first = gate.EnterAsync(CancellationToken);
			Assert.True(first.IsCompletedSuccessfully);
			await first;
			Task[] callers = [.. Enumerable.Range(0, 6).Select(EnterAndExitAsync)];
			Assert.All(callers, static caller => Assert.False(caller.IsCompleted));
			Assert.Empty(entered);

			gate.Exit();
			await Task.WhenAll(callers).WaitAsync(s_timeout, CancellationToken);
			Assert.Equal(Enumerable.Range(0, 6), entered);

			async Task EnterAndExitAsync(int caller)
			{
				await gate.EnterAsync(CancellationToken);
				entered.Add(caller);
				await Task.Yield();
				Assert.Equal(caller, entered[^1]);
				gate.Exit();
			}
		}

		AssertFree(gate);
	}

	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	public async Task A_canceled_caller_leaves_the_queue_at_once_and_keeps_the_order_of_the_others(int canceled)
	{
		AsyncGate gate = new();
		using CancellationTokenSource source = new();
		await gate.EnterAsync(CancellationToken);
		Task[] callers =
		[
			.. Enumerable.Range(0, 4).Select(i => gate.EnterAsync(i == canceled ? source.Token : CancellationToken)),
		];

		// Nobody has left yet, and the canceled caller already knows. It isn't awaited before the others get in.
		source.Cancel();
		OperationCanceledException exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(
			() => callers[canceled].WaitAsync(s_timeout, CancellationToken));
		Assert.Equal(source.Token, exception.CancellationToken);
		Assert.True(callers[canceled].IsCanceled);

		foreach (Task caller in callers.Where((_, i) => i != canceled))
		{
			Assert.False(caller.IsCompleted);
			gate.Exit();
			await caller.WaitAsync(s_timeout, CancellationToken);
		}

		gate.Exit();
		AssertFree(gate);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task A_caller_whose_token_is_already_canceled_never_gets_in(bool isHeld)
	{
		AsyncGate gate = new();
		if (isHeld)
		{
			await gate.EnterAsync(CancellationToken);
		}

		Task canceled = gate.EnterAsync(new CancellationToken(canceled: true));

		Assert.True(canceled.IsCanceled);
		_ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);
		if (isHeld)
		{
			gate.Exit();
		}

		AssertFree(gate);
	}

	[Fact]
	public async Task A_canceled_caller_that_nobody_awaits_does_not_keep_others_out()
	{
		AsyncGate gate = new();
		using CancellationTokenSource source = new();
		await gate.EnterAsync(CancellationToken);
		_ = gate.EnterAsync(source.Token);
		Task next = gate.EnterAsync(CancellationToken);

		source.Cancel();
		gate.Exit();

		await next.WaitAsync(s_timeout, CancellationToken);
		gate.Exit();
		AssertFree(gate);
	}

	[Fact]
	public async Task A_caller_that_is_canceled_after_the_gate_was_handed_to_it_is_inside()
	{
		AsyncGate gate = new();
		using CancellationTokenSource source = new();
		await gate.EnterAsync(CancellationToken);
		Task handed = gate.EnterAsync(source.Token);

		gate.Exit();
		source.Cancel();

		Assert.True(handed.IsCompletedSuccessfully);
		await handed;
		Task next = gate.EnterAsync(CancellationToken);
		Assert.False(next.IsCompleted);
		gate.Exit();
		await next.WaitAsync(s_timeout, CancellationToken);
		gate.Exit();
		AssertFree(gate);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task A_caller_never_continues_inside_the_call_that_lets_it_in_or_cancels_it(bool cancels)
	{
		AsyncGate gate = new();
		using CancellationTokenSource source = new();
		using ManualResetEventSlim hasReturned = new();
		await gate.EnterAsync(CancellationToken);
		Task<bool> caller = WaitForReturnAsync();

		if (cancels)
		{
			source.Cancel();
		}
		else
		{
			gate.Exit();
		}

		// Inside the call, the caller would block it, and this would only run after the caller has given up.
		hasReturned.Set();
		Assert.True(await caller);

		async Task<bool> WaitForReturnAsync()
		{
			try
			{
				await gate.EnterAsync(source.Token).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
			}

			return hasReturned.Wait(TimeSpan.FromSeconds(5), CancellationToken);
		}
	}

	[Fact]
	public async Task A_caller_keeps_its_execution_context()
	{
		AsyncGate gate = new();
		AsyncLocal<string> local = new();
		await gate.EnterAsync(CancellationToken);
		local.Value = "caller";
		Task<string?> caller = GetAfterEnteringAsync();
		local.Value = "leaver";

		gate.Exit();

		Assert.Equal("caller", await caller.WaitAsync(s_timeout, CancellationToken));

		async Task<string?> GetAfterEnteringAsync()
		{
			await gate.EnterAsync(CancellationToken).ConfigureAwait(false);

			return local.Value;
		}
	}

	[Fact]
	public async Task The_token_of_an_earlier_caller_cannot_reach_the_next_one()
	{
		AsyncGate gate = new();
		using CancellationTokenSource earlier = new();
		await gate.EnterAsync(CancellationToken);
		Task first = gate.EnterAsync(earlier.Token);
		gate.Exit();
		await first;
		Task second = gate.EnterAsync(CancellationToken);

		earlier.Cancel();

		Assert.True(first.IsCompletedSuccessfully);
		Assert.False(second.IsCompleted);
		gate.Exit();
		await second.WaitAsync(s_timeout, CancellationToken);
		gate.Exit();
		AssertFree(gate);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void Neither_the_gate_nor_a_token_keeps_a_caller_that_no_longer_waits_in_memory(bool cancels)
	{
		AsyncGate gate = new();
		using CancellationTokenSource source = new();

		WeakReference caller = EnterAndExit();
		GC.Collect();

		Assert.False(caller.IsAlive);
		AssertFree(gate);
		GC.KeepAlive(source);

		// In a method of its own, so that no variable refers to the task anymore.
		[MethodImpl(MethodImplOptions.NoInlining)]
		WeakReference EnterAndExit()
		{
			Assert.True(gate.EnterAsync(CancellationToken.None).IsCompletedSuccessfully);
			Task waiting = gate.EnterAsync(source.Token);
			if (cancels)
			{
				source.Cancel();
				Assert.True(waiting.IsCanceled);
				gate.Exit();
			}
			else
			{
				gate.Exit();
				Assert.True(waiting.IsCompletedSuccessfully);
				gate.Exit();
			}

			return new WeakReference(waiting);
		}
	}

	[Fact]
	public async Task Leaving_a_gate_that_nobody_entered_fails()
	{
		AsyncGate gate = new();

		_ = Assert.Throws<SynchronizationLockException>(gate.Exit);
		await gate.EnterAsync(CancellationToken);
		gate.Exit();

		_ = Assert.Throws<SynchronizationLockException>(gate.Exit);
		AssertFree(gate);
	}

	[Fact]
	public async Task A_caller_that_is_let_in_and_canceled_at_the_same_time_is_either_inside_or_canceled()
	{
		AsyncGate gate = new();
		using Barrier barrier = new(2);
		int inside = 0;
		int canceled = 0;
		CancellationTokenSource source = new();
		const int ROUNDS = 20_000;
		Task canceling = Task.Factory.StartNew(
			() =>
			{
				for (int i = 0; i < ROUNDS; i++)
				{
					Assert.True(barrier.SignalAndWait(s_timeout, CancellationToken));
					Thread.SpinWait(i % 64);
					source.Cancel();
					Assert.True(barrier.SignalAndWait(s_timeout, CancellationToken));
				}
			},
			CancellationToken,
			TaskCreationOptions.LongRunning,
			TaskScheduler.Default);
		await Task.Factory.StartNew(
			() =>
			{
				for (int i = 0; i < ROUNDS; i++)
				{
					source = new CancellationTokenSource();
					Assert.True(gate.EnterAsync(CancellationToken).IsCompletedSuccessfully);
					Task racing = EnterAsync(source.Token);
					Task next = EnterAsync(CancellationToken);
					Assert.True(barrier.SignalAndWait(s_timeout, CancellationToken));
					Thread.SpinWait(63 - (i % 64));
					gate.Exit();
					Assert.True(barrier.SignalAndWait(s_timeout, CancellationToken));
					Assert.True(Task.WaitAll([racing, next], (int)s_timeout.TotalMilliseconds, CancellationToken));
				}
			},
			CancellationToken,
			TaskCreationOptions.LongRunning,
			TaskScheduler.Default);
		await canceling;

		// The other callers always get in.
		Assert.Equal(2 * ROUNDS, inside + canceled);
		Assert.True(inside >= ROUNDS);
		AssertFree(gate);

		async Task EnterAsync(CancellationToken cancellationToken)
		{
			try
			{
				await gate.EnterAsync(cancellationToken).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				_ = Interlocked.Increment(ref canceled);

				return;
			}

			inside++;
			gate.Exit();
		}
	}

	[Fact]
	public async Task A_caller_that_is_canceled_while_it_joins_the_queue_does_not_stay_in_it()
	{
		const int ROUNDS = 20_000;
		AsyncGate gate = new();
		await gate.EnterAsync(CancellationToken);
		CancellationTokenSource[] sources = [.. Enumerable.Range(0, ROUNDS).Select(static _ => new CancellationTokenSource())];
		int started = -1;
		Task canceling = Task.Factory.StartNew(
			() =>
			{
				for (int i = 0; i < ROUNDS; i++)
				{
					// Sleeping would take longer than everything else in a round.
					SpinWait spinner = default;
					while (Volatile.Read(ref started) < i)
					{
						spinner.SpinOnce(sleep1Threshold: -1);
					}

					sources[i].Cancel();
				}
			},
			CancellationToken,
			TaskCreationOptions.LongRunning,
			TaskScheduler.Default);

		for (int i = 0; i < ROUNDS; i++)
		{
			// The two threads need different times to get here, so this moves one past the other.
			Volatile.Write(ref started, i);
			Thread.SpinWait(i % 32);
			Task caller = gate.EnterAsync(sources[i].Token);

			// Nobody leaves the gate, so only the cancellation can end this.
			await caller.WaitAsync(s_timeout, CancellationToken)
				.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
			Assert.True(caller.IsCanceled);
		}

		await canceling;
		gate.Exit();
		AssertFree(gate);
	}

	[Fact]
	public async Task Nobody_is_lost_or_let_in_twice_while_many_callers_are_canceled_at_random()
	{
		const int CALLERS = 16;
		const int ROUNDS = 10_000;
		AsyncGate gate = new();
		int inside = 0;
		int entered = 0;
		int canceled = 0;

		await Task.WhenAll(Enumerable.Range(0, CALLERS).Select(caller => Task.Run(() => CallAsync(new Random(caller)))))
			.WaitAsync(s_timeout, CancellationToken);

		Assert.Equal(CALLERS * ROUNDS, entered + canceled);
		Assert.True(canceled > 0);
		AssertFree(gate);

		async Task CallAsync(Random random)
		{
			for (int i = 0; i < ROUNDS; i++)
			{
				using CancellationTokenSource source = new();
				Task canceling = random.Next(4) == 0 ? Task.Run(source.Cancel, CancellationToken) : Task.CompletedTask;
				try
				{
					await gate.EnterAsync(source.Token).ConfigureAwait(false);
				}
				catch (OperationCanceledException)
				{
					_ = Interlocked.Increment(ref canceled);
					await canceling.ConfigureAwait(false);

					continue;
				}

				Assert.Equal(1, Interlocked.Increment(ref inside));
				entered++;
				if (random.Next(8) == 0)
				{
					await Task.Yield();
				}

				Assert.Equal(0, Interlocked.Decrement(ref inside));
				gate.Exit();
				await canceling.ConfigureAwait(false);
			}
		}
	}

	private static void AssertFree(AsyncGate gate)
	{
		Assert.True(gate.EnterAsync(CancellationToken.None).IsCompletedSuccessfully);
		gate.Exit();
	}
}
