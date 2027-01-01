namespace SymNet.Analysis;

/// <summary>
/// Represents a reason for an exception that a documentation comment describes.
/// </summary>
/// <param name="Type">The name of the exception's type, without its namespace.</param>
/// <param name="Text">The reason for the exception, or <see langword="null"/> if the comment doesn't say it.</param>
public sealed record ExceptionDocumentation(string Type, string? Text);
