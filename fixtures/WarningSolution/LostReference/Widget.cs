namespace LostReference;

public sealed class Widget
{
	// Only a method body uses the lost assembly, so every declaration still compiles.
	public void Update()
	{
		Lost.Updater.Update(this);
	}
}
