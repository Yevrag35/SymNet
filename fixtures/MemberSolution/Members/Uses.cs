namespace Members;

// Uses each overload on a line of its own.
public class Uses
{
	public void UseAll(Counter counter, List<int> list, Timer timer)
	{
		counter.Reset();
		counter.Reset(1);
		counter.Reset(list);
		counter.Reset("reason");
		list.Reset("reason");
		timer.Reset();
		_ = counter + counter;
		_ = +counter;
		_ = checked(counter + counter);
		_ = list - list;
		_ = counter[0];
		_ = counter["name"];
		_ = new Counter(2);
		_ = Command.Reset;
	}
}
