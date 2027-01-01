using Contracts;

namespace Models;

file class Minion : Player
{
}

file sealed class Captain : Minion
{
	public int FromA { get; set; }
}
