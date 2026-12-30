namespace Rendering;

file sealed class Helper
{
	public int FromA { get; set; }

	public string Name => "A";

	public override string ToString() => this.Name;
}
