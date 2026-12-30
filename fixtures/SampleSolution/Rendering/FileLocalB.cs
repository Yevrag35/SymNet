namespace Rendering;

file sealed class Helper
{
	public int FromB { get; set; }

	public string Name => "B";

	public override string ToString() => this.Name;
}
