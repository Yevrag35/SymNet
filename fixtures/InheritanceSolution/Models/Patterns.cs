using Contracts;

namespace Models;

public class PatternUses
{
	public string Describe(Gauge gauge)
	{
		return gauge switch
		{
			[] => "empty",
			[1, 2, ..] => "start",
			[_, .. var rest] => $"{rest.Size}",
			_ => "",
		};
	}

	public void Match(object any, Dial dial)
	{
		if (any is Gauge and [.., 3]
			&& dial is [.. { Size: 2 }, _])
		{
			return;
		}

		switch (any)
		{
			case Shelf
				and [
					[4],
					_,
				]:
				break;
		}
	}

	public void Extend(Beam beam)
	{
		_ = beam is [5, .. var rest] && rest is not null;
	}

	// None of these use anything from a class in this solution.
	public void Other(string text, int[] numbers, List<int> list)
	{
		_ = text is ['a', .. var rest] && rest.Length > 0;
		_ = numbers is [1, .. var others] && others.Length > 0;
		_ = list is [1, ..];
	}
}
