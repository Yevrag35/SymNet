using Library;

namespace Broken;

/// <summary>Only names a property of a bell with character references: Vol&#117;me.</summary>
public class CharacterReferences
{
	/// <summary>Is like <see cref="Missing.Vol&#117;me"/>.</summary>
	/// <remarks>Is also like <see cref="Missing.&#x56;olume"/>.</remarks>
	/// <returns>What <see cref="Bell.Volum&#101;"/> is.</returns>
	public int Check() => 0;
}
