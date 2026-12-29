namespace SymNet.Analysis;

/// <summary>
/// Represents a failure that the caller can understand and act on, such as a solution that can't be opened or a type
/// that doesn't exist.
/// </summary>
/// <remarks>
/// The message is written for the caller and is safe to show as is.
/// </remarks>
public sealed class AnalysisException : Exception
{
	/// <summary>
	/// Initializes a new <see cref="AnalysisException"/> instance with a message.
	/// </summary>
	/// <param name="message">The message that tells the caller what went wrong.</param>
	public AnalysisException(string message)
		: base(message)
	{
	}

	/// <summary>
	/// Initializes a new <see cref="AnalysisException"/> instance with a message and the exception that caused it.
	/// </summary>
	/// <param name="message">The message that tells the caller what went wrong.</param>
	/// <param name="innerException">The exception that caused this one.</param>
	public AnalysisException(string message, Exception innerException)
		: base(message, innerException)
	{
	}
}
