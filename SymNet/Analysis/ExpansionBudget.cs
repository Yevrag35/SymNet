using System.Xml.Linq;

namespace SymNet.Analysis;

/// <summary>
/// Represents what can still be done to put one comment of an answer together.
/// </summary>
/// <remarks>
/// <para>
/// Everything that can multiply asks for its cost first, and isn't done if that is refused. Nothing is granted after that, so
/// whoever gets an incomplete result can find out later that it is one.
/// </para>
/// <para>
/// It only ever subtracts costs that are smaller than what is left, so no sum can overflow.
/// </para>
/// </remarks>
internal sealed class ExpansionBudget
{
	/// <summary>
	/// Gets a value that indicates whether anything was refused.
	/// </summary>
	/// <value>
	/// <see langword="true"/> if so, which means that nothing of the comment that inherits can be used; otherwise,
	/// <see langword="false"/>.
	/// </value>
	public bool IsExhausted { get; private set; }

	/// <summary>
	/// Gets the cost of what can still be done.
	/// </summary>
	/// <value>The cost, which is never negative.</value>
	public long Remaining { get; private set; } = DocumentationLimits.EXPANSION_BUDGET;

	/// <summary>
	/// Gives back what was spent on something that has to be done again and is paid for then.
	/// </summary>
	/// <param name="cost">The cost, which was granted before.</param>
	public void Return(long cost)
	{
		this.Remaining += cost;
	}

	/// <summary>
	/// Asks for a cost.
	/// </summary>
	/// <param name="cost">The cost, which isn't negative.</param>
	/// <returns>
	/// <see langword="true"/> if it is granted; otherwise, <see langword="false"/>, also if anything else was refused before.
	/// </returns>
	public bool TrySpend(long cost)
	{
		if (this.IsExhausted || cost > this.Remaining)
		{
			this.IsExhausted = true;

			return false;
		}

		this.Remaining -= cost;

		return true;
	}

	/// <summary>
	/// Asks for the cost of passing entries of lists on or comparing them.
	/// </summary>
	/// <param name="count">The number of entries, which isn't negative.</param>
	/// <returns>What <see cref="TrySpend"/> returns.</returns>
	public bool TrySpendEntries(long count)
	{
		// The division can't overflow, unlike a product that is compared afterwards.
		return this.TrySpend(
			count > this.Remaining / DocumentationLimits.ENTRY_COST ? long.MaxValue : count * DocumentationLimits.ENTRY_COST);
	}

	/// <summary>
	/// Asks for the cost of evaluating a path.
	/// </summary>
	/// <param name="comment">The comment that it is evaluated for.</param>
	/// <returns>What <see cref="TrySpend"/> returns.</returns>
	public bool TrySpendPath(XElement comment)
	{
		long size = DocumentationInheritance.Measure(
			comment,
			DocumentationInheritance.NameChanges.None,
			DocumentationLimits.MAX_COMMENT_SIZE);

		return this.TrySpend(DocumentationLimits.PATH_COST + (size / 8));
	}
}
