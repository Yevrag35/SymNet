using Microsoft.CodeAnalysis;

namespace SymNet.Analysis;

/// <summary>
/// Represents a cref that is written as a documentation ID, such as <c>M:Core.Buffer.Run</c>, along with what it can mean.
/// </summary>
/// <param name="Document">The document that contains the cref.</param>
/// <param name="Start">The position of the ID in the text of the document.</param>
/// <param name="Symbols">
/// The definitions of the types or members with the ID, as the project of the document sees them. The solution declares at least
/// one of them. The same one can be there twice.
/// </param>
/// <param name="IsAmbiguous">
/// <see langword="true"/> if they aren't all the same type or member; otherwise, <see langword="false"/>.
/// </param>
internal sealed record IdCref(Document Document, int Start, OneOrListOf<ISymbol> Symbols, bool IsAmbiguous);
