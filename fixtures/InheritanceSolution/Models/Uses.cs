using Contracts;

namespace Models;

public static class Uses
{
	public static int Use(Deed deed, DeedBase first, Heist heist, Encore encore, Motor motor, Car car)
	{
		deed.Run(1);
		deed.Stop();
		first.Run(2);
		first.Run();
		heist.Run(3);
		encore.Run(4);
		motor.Run(5);
		((Deed)motor).Run(6);
		car.Start();
		((Plugins.IStartable)car).Start();
		Plugins.Stage.Open(car, deed, encore);
		new IntStore().Keep(7);
		new CopperStore().Keep(8);
		deed.Done += static (_, _) => { };

		return deed.Cost + first.Cost + heist.Cost + deed[0] + first[1] + nameof(DeedBase.Run).Length + typeof(Deed).Name.Length;
	}
}
