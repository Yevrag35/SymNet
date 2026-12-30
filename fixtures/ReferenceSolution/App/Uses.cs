using Library;
using Chime = Library.Bell;

namespace App;

/// <summary>Uses a <see cref="Bell"/> in as many ways as possible.</summary>
[Loud]
public class Uses
{
	private readonly Bell _bell = new();

	public string Name => nameof(Bell.Ring);

	public void RingAll(IAlarm alarm, Bell bell, Siren siren, Phone phone)
	{
		alarm.Ring();
		bell.Ring();
		siren.Ring();
		phone.Ring();
		Action later = bell.Ring;
		new List<Bell>().ForEach(each => each.Ring());
	}

	public void Extend(Bell bell)
	{
		bell.RingTwice();
		BellExtensions.RingTwice(bell);
	}

	public void Hide(Bell bell, object any)
	{
		using (Chime chime = new Chime(3))
		{
			_ = chime + bell;
		}

		_ = any.ToString();
		_ = bell.ToString();
	}
}
