namespace SymNet.Analysis;

/// <summary>
/// Represents the failure to use a part of Roslyn that isn't public, because the version of Roslyn in use doesn't have
/// it in the form that SymNet expects.
/// </summary>
internal sealed class RoslynIncompatibleException : Exception
{
	/// <summary>
	/// Initializes a new <see cref="RoslynIncompatibleException"/> instance with a message and the exception that caused it.
	/// </summary>
	/// <param name="message">The message that says that SymNet isn't compatible with Roslyn, and why.</param>
	/// <param name="innerException">The exception that the runtime threw.</param>
	public RoslynIncompatibleException(string message, Exception innerException)
		: base(message, innerException)
	{
	}
}
