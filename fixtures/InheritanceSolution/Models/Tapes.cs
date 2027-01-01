using Contracts;
using Plugins;

namespace Models;

public class TapeUses
{
	private static readonly Range s_middle = 1..3;

	public void Cut(Tape tape, Range range, Tape? other)
	{
		_ = tape[1..3];
		_ = tape[2..];
		_ = tape[range];
		_ = tape[s_middle];
		_ = other?[..4];
		_ = other?[..5].Number;
		_ = tape[1..][2..3];
		_ = tape.Slice(6, 7);
		_ = tape.Slice(8);
	}

	public void Pick(Tape tape, Index index, Tape? other)
	{
		_ = tape[^1];
		_ = tape[index];
		_ = tape[(Index)2];
		_ = tape[^tape.Length];
		tape[^3] = tape;
		_ = tape[4];
		_ = other?[^5];
		_ = other?[^6].Number;
		other?[^7] = tape;
		other?[8] = tape;
		_ = other?[9].Number;
		_ = other?[1..2][^1].Number;
		_ = new Tape { [^1] = tape };
	}

	public void Derive(Reel reel)
	{
		_ = reel[^1];
		_ = reel[1..];
	}

	public void Track<T>(ITrack track, T generic)
		where T : ITrack
	{
		_ = track[^1];
		_ = track[1..];
		_ = generic[^2];
		_ = generic[2..];
	}

	// The class declares these indexers itself, so the compiler doesn't need anything else from it.
	public void Read(Log log, Log? other)
	{
		_ = log[^1];
		_ = log[1..];
		_ = other?[1..].Length;
		other?[^2] = 3;
	}

	public void Unroll(Roll<string> roll)
	{
		_ = roll[^1];
		_ = roll[1..];
		_ = roll[1..3];
	}

	public void Extend(Strip strip, Band<int> band, Ribbon ribbon)
	{
		_ = strip[^1];
		_ = strip[1..];
		_ = band[^1];
		_ = band[1..];
		_ = ribbon[1..];
	}

	public void Wind(Spool spool)
	{
		_ = spool[^1];
		_ = spool[1..];
	}

	// None of these use anything from a class in this solution.
	public void Other(string text, int[] numbers, List<int> list, Range range)
	{
		_ = text[1..];
		_ = numbers[^1];
		_ = numbers[range];
		_ = list[^1];
	}
}
