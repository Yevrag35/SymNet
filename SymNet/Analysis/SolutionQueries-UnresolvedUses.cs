using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Text;

namespace SymNet.Analysis;

public static partial class SolutionQueries
{
	private const string ATTRIBUTE_SUFFIX = "Attribute";
	private const int LARGE_FILE_LENGTH = 40_960;

	/// <summary>
	/// The characters that every identifier contains whose text differs from its name.
	/// </summary>
	/// <remarks>
	/// They are the start of an escape, the start of a character reference in a cref, and the invisible characters that the
	/// compiler leaves out of a name.
	/// </remarks>
	private static readonly SearchValues<char> s_respellings = CreateRespellings();

	/// <summary>
	/// Creates the set of characters that show that the text of an identifier can differ from its name.
	/// </summary>
	/// <returns>The set.</returns>
	private static SearchValues<char> CreateRespellings()
	{
		List<char> characters = ['\\', '&'];
		for (int i = 0; i <= char.MaxValue; i++)
		{
			if (char.GetUnicodeCategory((char)i) == UnicodeCategory.Format)
			{
				characters.Add((char)i);
			}
		}

		return SearchValues.Create(CollectionsMarshal.AsSpan(characters));
	}

	/// <summary>
	/// Finds the places in a file where an identifier can have one of several names.
	/// </summary>
	/// <param name="source">The file, which remembers where names can be respelled.</param>
	/// <param name="text">The text of the file.</param>
	/// <param name="names">The names, of which the last one is part of each of the others.</param>
	/// <returns>
	/// The positions, in order, or <see langword="null"/> if there are none. Only the syntax at a position shows whether there
	/// is an identifier, and what its name is.
	/// </returns>
	private static List<int>? FindCandidates(SearchedDocument source, SourceText text, string[] names)
	{
		string name = names[^1];
		if (text.Length < LARGE_FILE_LENGTH)
		{
			return FindCandidates(source, text.ToString(), name);
		}

		// Roslyn keeps the text of a normal file in one string, but would have to create one for a file of this length.
		char[] buffer = ArrayPool<char>.Shared.Rent(text.Length);
		try
		{
			text.CopyTo(0, buffer, 0, text.Length);

			return FindCandidates(source, buffer.AsSpan(0, text.Length), name);
		}
		finally
		{
			ArrayPool<char>.Shared.Return(buffer);
		}
	}

	/// <summary>
	/// Finds the places in text where an identifier can have a specific name.
	/// </summary>
	/// <param name="source">The file that contains the text.</param>
	/// <param name="text">The text.</param>
	/// <param name="name">The name, or what all of the names have in common.</param>
	/// <returns>The positions, in order, or <see langword="null"/> if there are none.</returns>
	private static List<int>? FindCandidates(SearchedDocument source, ReadOnlySpan<char> text, string name)
	{
		List<int>? positions = null;
		int run = 0;
		int next = text.IndexOf(name, StringComparison.Ordinal);
		for (int start = 0; next >= 0; next = text[start..].IndexOf(name, StringComparison.Ordinal))
		{
			int position = start + next;
			int first = position;
			while (first > start && SyntaxFacts.IsIdentifierPartCharacter(text[first - 1]))
			{
				first--;
			}

			// Without anything else since the previous match, both are in the same run of identifier characters.
			if (first > start)
			{
				run = first;
			}

			// The run is one longer identifier, unless it starts with a number, an escape, or the suffix of a string. The
			// name can directly follow those in code that doesn't compile.
			if (run == position
				|| !SyntaxFacts.IsIdentifierStartCharacter(text[run])
				|| (run > 0 && text[run - 1] is '\\' or '"'))
			{
				(positions ??= []).Add(position);
			}

			// A name can overlap itself, and then only the later match may be an identifier, as with u8u in "text"u8u8u.
			start = position + 1;
		}

		// A file that never contains the name as it is can still contain another spelling of it. Where a longer name is only
		// respelled in the rest of it, the search above already found the part that all of the names have in common.
		int matches = positions?.Count ?? 0;
		foreach (Respelling respelling in source.Respellings ??= FindRespellings(text))
		{
			if (respelling.Character is not char character || name.Contains(character))
			{
				(positions ??= []).Add(respelling.Position);
			}
		}

		if (matches > 0 && positions!.Count > matches)
		{
			positions.Sort();
		}

		return positions;
	}

	/// <summary>
	/// Finds the token at a position, however deep it is inside directives, documentation comments, or skipped text.
	/// </summary>
	/// <param name="root">The root of the source file.</param>
	/// <param name="position">The position.</param>
	/// <returns>The token, or a token without a kind if the position is in trivia that has no tokens.</returns>
	private static SyntaxToken FindExactToken(SyntaxNode root, int position)
	{
		// Roslyn's own option to look inside trivia only goes one level deep.
		SyntaxNode? node = root;
		while (node is not null)
		{
			SyntaxToken token = node.FindToken(position);
			if (token.Span.Contains(position))
			{
				return token;
			}

			node = node.FindTrivia(position).GetStructure();
		}

		return default;
	}

	/// <summary>
	/// Finds the places that can make the text of an identifier differ from its name.
	/// </summary>
	/// <param name="text">The text of a file.</param>
	/// <returns>The places, in order. Only the syntax shows whether there is an identifier.</returns>
	private static Respelling[] FindRespellings(ReadOnlySpan<char> text)
	{
		List<Respelling>? respellings = null;
		int next = text.IndexOfAny(s_respellings);
		for (int start = 0; next >= 0; next = text[start..].IndexOfAny(s_respellings))
		{
			int position = start + next;
			if (GetRespelling(text, position) is Respelling respelling)
			{
				(respellings ??= []).Add(respelling);
			}

			start = position + 1;
		}

		return respellings is null ? [] : [.. respellings];
	}

	/// <summary>
	/// Finds the places that use a symbol's name without the compiler knowing what it refers to.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Compile errors alone don't show these places. In <c>x.Run()</c>, where the type of <c>x</c> is missing, the only
	/// error is where <c>x</c> gets its value. Every project is searched, because one that lost its reference to the
	/// symbol's project is a likely place.
	/// </para>
	/// <para>
	/// The text of a file shows where to look, so the syntax tree is only visited at those positions, and the compiler is
	/// only asked about names that Roslyn's search didn't already resolve.
	/// </para>
	/// </remarks>
	/// <param name="loaded">The solution to search.</param>
	/// <param name="owner">The project that declares the symbol. Its other target frameworks are skipped.</param>
	/// <param name="symbol">The symbol.</param>
	/// <param name="groups">What Roslyn found when it searched for references to the symbol.</param>
	/// <param name="maxResults">The highest number of places to return.</param>
	/// <param name="cancellationToken">The token that cancels the search.</param>
	/// <returns>
	/// The number of places, and the first of them, ordered by project, file, and position; or <see langword="null"/> if code
	/// uses the symbol without a name.
	/// </returns>
	private static async Task<(int Total, IReadOnlyList<UnresolvedFile> Files)?> FindUnresolvedAsync(
		LoadedSolution loaded,
		Project owner,
		ISymbol symbol,
		ImmutableArray<ReferencedSymbol> groups,
		int maxResults,
		CancellationToken cancellationToken)
	{
		string[] names = GetNames(symbol);
		if (names.Length == 0)
		{
			return null;
		}

		// An extension block is a type without a name, so nothing refers to it.
		if (names[^1].Length == 0)
		{
			return (0, []);
		}

		ImmutableArray<SearchedDocument> documents = await loaded.GetDocumentsAsync(cancellationToken).ConfigureAwait(false);
		ConcurrentBag<(SearchedDocument Source, SourceText? Text, List<int>? Candidates)> matches = [];
		_ = Parallel.For(0, documents.Length, new ParallelOptions { CancellationToken = cancellationToken }, i =>
		{
			SearchedDocument source = documents[i];
			Document document = source.Document;
			if (document.Project.Id != owner.Id && document.Project.FilePath == owner.FilePath)
			{
				return;
			}

			// Compiling the project already read the text. If Roslyn has let go of it since then, getting it takes a while.
			if (!document.TryGetText(out SourceText? text))
			{
				matches.Add((source, null, null));
			}
			else if (FindCandidates(source, text, names) is List<int> candidates)
			{
				matches.Add((source, text, candidates));
			}
		});

		HashSet<(SyntaxTree Tree, int Start)> resolved = GetResolvedPlaces(groups);
		ConcurrentBag<UnresolvedPlace> found = [];
		await Parallel.ForEachAsync(matches, cancellationToken, async (match, token) =>
		{
			Document document = match.Source.Document;
			SourceText text = match.Text ?? await document.GetTextAsync(token).ConfigureAwait(false);
			if ((match.Candidates ?? FindCandidates(match.Source, text, names)) is not List<int> candidates
				|| await document.GetSyntaxRootAsync(token).ConfigureAwait(false) is not SyntaxNode root)
			{
				return;
			}

			OneOrListOf<SimpleNameSyntax> uses = GetUses(root, candidates, names, resolved);
			if (uses.Count == 0
				|| await document.GetSemanticModelAsync(token).ConfigureAwait(false) is not SemanticModel model)
			{
				return;
			}

			UnresolvedSource? source = null;
			foreach (SimpleNameSyntax use in uses)
			{
				if (GetUnresolvedReason(model, use, token) is string reason)
				{
					source ??= new UnresolvedSource(
						new ProjectKey(loaded.GetIdentity(document.Project)),
						loaded.GetRelativePath(root.SyntaxTree.FilePath),
						document is SourceGeneratedDocument,
						text);
					found.Add(new UnresolvedPlace(source, text.Lines.GetLinePosition(use.Identifier.SpanStart), reason));
				}
			}
		}).ConfigureAwait(false);

		UnresolvedPlace[] places = [.. found];
		Array.Sort(places);

		return (places.Length, Group(places.AsSpan(0, Math.Min(places.Length, maxResults))));
	}

	/// <summary>
	/// Gets the names that code can use to refer to a symbol.
	/// </summary>
	/// <param name="symbol">The symbol.</param>
	/// <returns>
	/// The names, or an empty array if code uses the symbol without a name, such as an operator. The last name is part of
	/// each of the others.
	/// </returns>
	private static string[] GetNames(ISymbol symbol)
	{
		return symbol switch
		{
			INamedTypeSymbol type when type.Name.Length > ATTRIBUTE_SUFFIX.Length
				&& type.Name.EndsWith(ATTRIBUTE_SUFFIX, StringComparison.Ordinal) =>
				[type.Name, type.Name[..^ATTRIBUTE_SUFFIX.Length]],
			IMethodSymbol { MethodKind: MethodKind.Constructor } => GetNames(symbol.ContainingType),
			IMethodSymbol { MethodKind: not (MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation) } => [],
			IPropertySymbol { IsIndexer: true } => [],
			// The name of an explicit implementation starts with the interface.
			_ => [symbol.Name[(symbol.Name.LastIndexOf('.') + 1)..]],
		};
	}

	/// <summary>
	/// Gets the places where Roslyn already found out what a name refers to.
	/// </summary>
	/// <param name="groups">What Roslyn found.</param>
	/// <returns>The start of each name, along with the syntax tree that it is in.</returns>
	private static HashSet<(SyntaxTree Tree, int Start)> GetResolvedPlaces(ImmutableArray<ReferencedSymbol> groups)
	{
		HashSet<(SyntaxTree Tree, int Start)> places = [];
		foreach (ReferencedSymbol group in groups)
		{
			ImmutableArray<ReferenceLocation> locations = group.Locations.ToImmutableArray();
			_ = places.EnsureCapacity(places.Count + locations.Length);
			for (int i = 0; i < locations.Length; i++)
			{
				// An implicit reference is at a name that can refer to something else.
				ref readonly ReferenceLocation reference = ref locations.ItemRef(i);
				if (!reference.IsCandidateLocation && !reference.IsImplicit)
				{
					_ = places.Add((reference.Location.SourceTree!, reference.Location.SourceSpan.Start));
				}
			}
		}

		return places;
	}

	/// <summary>
	/// Gets what a character that can be part of another spelling does to the name of an identifier.
	/// </summary>
	/// <param name="text">The text of a file.</param>
	/// <param name="position">The position of the character.</param>
	/// <returns>The place, or <see langword="null"/> if it can't be part of an identifier.</returns>
	private static Respelling? GetRespelling(ReadOnlySpan<char> text, int position)
	{
		char following = position + 1 < text.Length ? text[position + 1] : '\0';
		if (text[position] == '&')
		{
			return following == '#' ? new Respelling(position, null) : null;
		}

		if (text[position] != '\\')
		{
			return new Respelling(position, null);
		}

		if (following is not ('u' or 'U'))
		{
			return null;
		}

		// The compiler makes do with fewer digits. The start of \Users in a path has none, so it doesn't stand for anything.
		ReadOnlySpan<char> digits = text[(position + 2)..];
		int length = 0;
		while (length < Math.Min(digits.Length, following == 'u' ? 4 : 8) && char.IsAsciiHexDigit(digits[length]))
		{
			length++;
		}

		if (!uint.TryParse(digits[..length], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint value)
			|| value > char.MaxValue
			|| !SyntaxFacts.IsIdentifierPartCharacter((char)value))
		{
			return null;
		}

		char character = (char)value;

		return new Respelling(position, char.GetUnicodeCategory(character) == UnicodeCategory.Format ? null : character);
	}

	/// <summary>
	/// Gets the reason that the compiler doesn't know what a name refers to.
	/// </summary>
	/// <param name="model">The semantic model of the source file.</param>
	/// <param name="name">The name.</param>
	/// <param name="cancellationToken">The token that cancels the lookup.</param>
	/// <returns>
	/// The reason, or <see langword="null"/> if the compiler does know, has candidates for it, or doesn't treat it as a
	/// reference.
	/// </returns>
	private static string? GetUnresolvedReason(
		SemanticModel model,
		SimpleNameSyntax name,
		CancellationToken cancellationToken)
	{
		SymbolInfo info = model.GetSymbolInfo(name, cancellationToken);
		if (info.Symbol is not null)
		{
			return null;
		}

		return info.CandidateReason switch
		{
			CandidateReason.LateBound => "Dynamic",
			// Neither the name that a using directive gives an alias nor a symbol in an #if directive refers to anything.
			CandidateReason.None when name.Parent is not NameEqualsSyntax { Parent: UsingDirectiveSyntax }
				&& name.FirstAncestorOrSelf<DirectiveTriviaSyntax>() is null => "NotFound",
			_ => null,
		};
	}

	/// <summary>
	/// Gets the uses of specific names that the compiler still has to be asked about.
	/// </summary>
	/// <param name="root">The root of the source file.</param>
	/// <param name="candidates">The positions to look at, in order.</param>
	/// <param name="names">The names.</param>
	/// <param name="resolved">The places where it is known what the name refers to.</param>
	/// <returns>The uses, in order, which don't include declarations.</returns>
	private static OneOrListOf<SimpleNameSyntax> GetUses(
		SyntaxNode root,
		List<int> candidates,
		string[] names,
		HashSet<(SyntaxTree Tree, int Start)> resolved)
	{
		// Most files have no use left, or a single one.
		OneOrListOf<SimpleNameSyntax> uses = default;
		int previous = -1;
		foreach (int position in candidates)
		{
			// One identifier can contain several of the positions, because each escape in it is one.
			SyntaxToken token = FindExactToken(root, position);
			if (token.IsKind(SyntaxKind.IdentifierToken)
				&& token.SpanStart != previous
				&& names.Contains(token.ValueText)
				&& token.Parent is SimpleNameSyntax name
				&& !resolved.Contains((root.SyntaxTree, token.SpanStart)))
			{
				previous = token.SpanStart;
				uses = uses.Add(name);
			}
		}

		return uses;
	}

	/// <summary>
	/// Describes unresolved uses, and groups them by project and file.
	/// </summary>
	/// <param name="places">The places, in the order to return them in.</param>
	/// <returns>The files, in the order of the first place in each.</returns>
	private static IReadOnlyList<UnresolvedFile> Group(ReadOnlySpan<UnresolvedPlace> places)
	{
		if (places.IsEmpty)
		{
			return [];
		}

		List<UnresolvedFile> files = [];
		Dictionary<(ProjectIdentity Project, string File, bool IsSourceGenerated), List<UnresolvedReference>> usesByFile = [];
		foreach (ref readonly UnresolvedPlace place in places)
		{
			UnresolvedSource source = place.Source;
			ProjectIdentity project = source.Project.Identity;
			if (!usesByFile.TryGetValue((project, source.File, source.IsSourceGenerated), out List<UnresolvedReference>? uses))
			{
				uses = [];
				usesByFile.Add((project, source.File, source.IsSourceGenerated), uses);
				files.Add(new UnresolvedFile(project, source.File, source.IsSourceGenerated, uses));
			}

			uses.Add(new UnresolvedReference(
				place.Position.Line + 1,
				place.Position.Character + 1,
				place.Reason,
				GetLine(source.Text, source.Text.Lines[place.Position.Line])));
		}

		return files;
	}

	/// <summary>
	/// Represents a place where the compiler doesn't know what a name refers to.
	/// </summary>
	/// <param name="Source">The file that contains the place.</param>
	/// <param name="Position">The line and the column that the name starts at.</param>
	/// <param name="Reason">The reason that the compiler doesn't know.</param>
	private readonly record struct UnresolvedPlace(UnresolvedSource Source, LinePosition Position, string Reason)
		: IComparable<UnresolvedPlace>
	{
		/// <summary>
		/// Compares this place with another one by project, file, and position.
		/// </summary>
		/// <param name="other">The other place.</param>
		/// <returns>A negative number if this place comes first, a positive number if it comes last, or zero.</returns>
		public int CompareTo(UnresolvedPlace other)
		{
			int result = 0;
			if (this.Source != other.Source)
			{
				result = this.Source.Project.CompareTo(other.Source.Project);
				if (result == 0)
				{
					result = string.CompareOrdinal(this.Source.File, other.Source.File);
				}
			}

			return result != 0 ? result : this.Position.CompareTo(other.Position);
		}
	}

	/// <summary>
	/// Represents a source file that contains names that the compiler can't resolve.
	/// </summary>
	private sealed class UnresolvedSource
	{
		/// <summary>
		/// Gets the path of the file.
		/// </summary>
		/// <value>The path, in the form used in results.</value>
		public string File { get; }

		/// <summary>
		/// Gets a value that indicates whether a source generator created the file.
		/// </summary>
		/// <value>
		/// <see langword="true"/> if a source generator created it; otherwise, <see langword="false"/>.
		/// </value>
		public bool IsSourceGenerated { get; }

		/// <summary>
		/// Gets the project that contains the file.
		/// </summary>
		/// <value>The project.</value>
		public ProjectKey Project { get; }

		/// <summary>
		/// Gets the text of the file.
		/// </summary>
		/// <value>The text.</value>
		public SourceText Text { get; }

		/// <summary>
		/// Initializes a new <see cref="UnresolvedSource"/> instance for a file of a project.
		/// </summary>
		/// <param name="project">The project.</param>
		/// <param name="file">The path of the file, in the form used in results.</param>
		/// <param name="isSourceGenerated">Whether a source generator created the file.</param>
		/// <param name="text">The text of the file.</param>
		public UnresolvedSource(ProjectKey project, string file, bool isSourceGenerated, SourceText text)
		{
			this.File = file;
			this.IsSourceGenerated = isSourceGenerated;
			this.Project = project;
			this.Text = text;
		}
	}
}
