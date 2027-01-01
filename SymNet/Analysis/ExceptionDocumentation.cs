namespace SymNet.Analysis;

/// <summary>
/// Represents a reason for an exception that a documentation comment describes.
/// </summary>
/// <param name="Type">
/// The name of the exception's type with its namespace. If the reference is ambiguous, it is only the name that the candidates
/// share, and if it doesn't refer to anything, it is as the author wrote it.
/// </param>
/// <param name="Text">The reason for the exception, or <see langword="null"/> if the comment doesn't say it.</param>
public sealed record ExceptionDocumentation(string Type, string? Text);
