namespace Contracts;

public abstract class Entity
{
}

public abstract class Combatant : Entity
{
}

public class Player : Combatant
{
}

public sealed class Warrior : Player
{
}

public sealed class Chest : Entity
{
}

public static class Rules
{
}

public enum Rarity
{
	Common,
}

public delegate void Strike(Combatant target);

public record Item;

public record Weapon(int Damage) : Item;

public sealed record Sword(int Damage) : Weapon(Damage);
