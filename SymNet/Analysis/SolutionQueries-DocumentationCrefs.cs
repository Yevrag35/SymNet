using System.Collections.Immutable;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Text;

namespace SymNet.Analysis;

public static partial class SolutionQueries
{
	/// <summary>
	/// Adds the documentation comments that the compiler uses for the declarations of a symbol.
	/// </summary>
	/// <remarks>
	/// If something other than whitespace is between two comments in front of a declaration, such as a directive, the compiler
	/// ignores the first one.
	/// </remarks>
	/// <param name="comments">The list to add to, in no particular order.</param>
	/// <param name="symbol">The symbol.</param>
	/// <param name="cancellationToken">The token that cancels the query.</param>
	private static void AddComments(
		List<DocumentationCommentTriviaSyntax> comments,
		ISymbol symbol,
		CancellationToken cancellationToken)
	{
		foreach (SyntaxReference reference in symbol.DeclaringSyntaxReferences)
		{
			int before = comments.Count;
			foreach (SyntaxTrivia trivia in GetDocumentedNode(reference, cancellationToken).GetLeadingTrivia().Reverse())
			{
				if (trivia.GetStructure() is DocumentationCommentTriviaSyntax comment)
				{
					comments.Add(comment);
				}
				else if (comments.Count > before
					&& !trivia.IsKind(SyntaxKind.WhitespaceTrivia)
					&& !trivia.IsKind(SyntaxKind.EndOfLineTrivia))
				{
					break;
				}
			}
		}
	}

	/// <summary>
	/// Gets the documentation comments that the compiler creates the XML of a symbol from.
	/// </summary>
	/// <param name="compilation">The compilation that declares the symbol.</param>
	/// <param name="symbol">The symbol, which can be an extension block or a property that a parameter of a record declares.</param>
	/// <param name="cancellationToken">The token that cancels the query.</param>
	/// <returns>The comments, in the order that the XML has them in.</returns>
	private static List<DocumentationCommentTriviaSyntax> GetComments(
		CSharpCompilation compilation,
		ISymbol symbol,
		CancellationToken cancellationToken)
	{
		List<DocumentationCommentTriviaSyntax> comments = [];
		if (symbol is INamedTypeSymbol { TypeKind: TypeKind.Extension } block)
		{
			// The compiler joins the comments of all blocks with the same receiver and type parameters.
			foreach (INamedTypeSymbol other in block.ContainingType.GetTypeMembers())
			{
				if (other.TypeKind == TypeKind.Extension && other.ExtensionMarkerName == block.ExtensionMarkerName)
				{
					AddComments(comments, other, cancellationToken);
				}
			}
		}
		else if (IsPositional(symbol, cancellationToken))
		{
			AddComments(comments, symbol.ContainingType, cancellationToken);
		}
		else
		{
			// The part that implements a partial member wins if both have a comment.
			if (GetPartialImplementation(symbol) is ISymbol implementation)
			{
				AddComments(comments, implementation, cancellationToken);
			}

			if (comments.Count == 0)
			{
				AddComments(comments, symbol, cancellationToken);
			}
		}

		if (comments.Count > 1)
		{
			// This isn't always the order of the declarations that a symbol lists.
			ImmutableArray<SyntaxTree> trees = compilation.SyntaxTrees;
			comments.Sort((x, y) => x.SyntaxTree == y.SyntaxTree
				? x.SpanStart.CompareTo(y.SpanStart)
				: trees.IndexOf(x.SyntaxTree).CompareTo(trees.IndexOf(y.SyntaxTree)));
		}

		return comments;
	}

	/// <summary>
	/// Gets the node whose documentation comment is that of a declaration.
	/// </summary>
	/// <param name="declaration">The reference to the declaration.</param>
	/// <param name="cancellationToken">The token that cancels the query.</param>
	/// <returns>The node. Fields that share a declaration also share its comment.</returns>
	private static SyntaxNode GetDocumentedNode(SyntaxReference declaration, CancellationToken cancellationToken)
	{
		SyntaxNode node = declaration.GetSyntax(cancellationToken);

		return node is VariableDeclaratorSyntax ? node.FirstAncestorOrSelf<BaseFieldDeclarationSyntax>() ?? node : node;
	}

	/// <summary>
	/// Gets the crefs and the includes in the source of a comment.
	/// </summary>
	/// <param name="compilation">The compilation that declares the symbol.</param>
	/// <param name="documented">The symbol that the comment belongs to.</param>
	/// <param name="cancellationToken">The token that cancels the query.</param>
	/// <returns>Both in the order that the XML has them in.</returns>
	private static (List<XmlAttributeSyntax> Crefs, List<XmlNodeSyntax> Includes) GetWrittenParts(
		CSharpCompilation compilation,
		ISymbol documented,
		CancellationToken cancellationToken)
	{
		List<XmlAttributeSyntax> crefs = [];
		List<XmlNodeSyntax> includes = [];
		bool isPositional = IsPositional(documented, cancellationToken);
		foreach (DocumentationCommentTriviaSyntax comment in GetComments(compilation, documented, cancellationToken))
		{
			if (!isPositional)
			{
				Collect(comment);

				continue;
			}

			// Only what the record says about the parameter is the documentation of the property.
			foreach (XmlNodeSyntax section in comment.Content)
			{
				if (section is XmlElementSyntax element && IsParameter(element, documented.Name))
				{
					foreach (XmlNodeSyntax content in element.Content)
					{
						Collect(content);
					}
				}
			}
		}

		return (crefs, includes);

		void Collect(SyntaxNode root)
		{
			foreach (SyntaxNode node in root.DescendantNodesAndSelf(static node => node is not (XmlAttributeSyntax or XmlTextSyntax)))
			{
				switch (node)
				{
					case XmlCrefAttributeSyntax cref:
						crefs.Add(cref);
						break;

					case XmlTextAttributeSyntax attribute when IsIdCref(attribute):
						crefs.Add(attribute);
						break;

					case XmlEmptyElementSyntax { Name: XmlNameSyntax name } empty when IsInclude(name):
						includes.Add(empty);
						break;

					case XmlElementSyntax { StartTag.Name: XmlNameSyntax name } element when IsInclude(name):
						includes.Add(element);
						break;

					default:
						break;
				}
			}
		}
	}

	/// <summary>
	/// Determines whether an element is an include.
	/// </summary>
	/// <param name="name">The name of the element.</param>
	/// <returns><see langword="true"/> if it is; otherwise, <see langword="false"/>.</returns>
	private static bool IsInclude(XmlNameSyntax name)
	{
		return name is { Prefix: null, LocalName.ValueText: "include" };
	}

	/// <summary>
	/// Determines whether an element describes a parameter with a specific name.
	/// </summary>
	/// <param name="element">The element.</param>
	/// <param name="name">The name of the parameter.</param>
	/// <returns><see langword="true"/> if it does; otherwise, <see langword="false"/>.</returns>
	private static bool IsParameter(XmlElementSyntax element, string name)
	{
		if (element.StartTag.Name is not { Prefix: null, LocalName.ValueText: "param" })
		{
			return false;
		}

		foreach (XmlAttributeSyntax attribute in element.StartTag.Attributes)
		{
			if (attribute is XmlNameAttributeSyntax parameter && parameter.Identifier.Identifier.ValueText == name)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Determines whether a parameter of a record declares a property.
	/// </summary>
	/// <param name="symbol">The symbol.</param>
	/// <param name="cancellationToken">The token that cancels the query.</param>
	/// <returns><see langword="true"/> if the symbol is such a property; otherwise, <see langword="false"/>.</returns>
	private static bool IsPositional(ISymbol symbol, CancellationToken cancellationToken)
	{
		return symbol is IPropertySymbol { DeclaringSyntaxReferences: [SyntaxReference declaration] }
			&& declaration.GetSyntax(cancellationToken) is ParameterSyntax;
	}

	/// <summary>
	/// Provides what the crefs in the documentation of one answer refer to.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The XML of a comment only has an ID for each cref. An ID doesn't say which project or file a symbol is from, or that the
	/// cref is ambiguous. So each cref is matched with the one in the source that it comes from, and bound again. The compiler
	/// never changes their order or number, and the ID confirms that they belong together. Only if they don't is the ID all that
	/// there is, and then it can be ambiguous too.
	/// </para>
	/// <para>
	/// What a cref refers to becomes an annotation of its attribute, which is where <see cref="DocumentationReader"/> looks for
	/// it. <see cref="Resolve"/> only adds those, because a comment can turn out not to be a part of the answer. Call
	/// <see cref="AddMentioned"/> and <see cref="AddSource"/> for everything that is, and then <see cref="ChooseNames"/>, before
	/// anything reads it.
	/// </para>
	/// </remarks>
	private sealed class CrefResolver
	{
		/// <summary>
		/// The text in front of the number in a cref that marks the place of an include. No symbol has such a name.
		/// </summary>
		private const string PLACEHOLDER = "__SymNetInclude";

		private readonly List<(SymbolKey[] Keys, CrefTarget Target)> _ambiguous = [];
		private readonly CancellationToken _cancellationToken;
		private readonly INamedTypeSymbol _documentedType;
		private readonly SymbolKeys _keys;
		private readonly Dictionary<SymbolKey, CrefTarget> _targets = [];

		// Everything that the answer names, in the order that it does, and whether the text of the documentation mentions it.
		private readonly OrderedDictionary<CrefTarget, bool> _named = [];
		private CSharpCompilation _compilation;
		private SemanticModel? _model;
		private List<string>? _unresolved;

		/// <summary>
		/// Gets the crefs in the answer that don't refer to anything.
		/// </summary>
		/// <value>The crefs as they are written, without repetitions, or <see langword="null"/> if there are none.</value>
		public IReadOnlyList<string>? Unresolved => _unresolved;

		/// <summary>
		/// Initializes a new <see cref="CrefResolver"/> instance for an answer.
		/// </summary>
		/// <param name="keys">The identities of the symbols that the query knows.</param>
		/// <param name="compilation">The compilation that declares the symbol that was asked about.</param>
		/// <param name="documentedType">The type that the answer is about, which isn't an extension block.</param>
		/// <param name="cancellationToken">The token that cancels the query.</param>
		public CrefResolver(
			SymbolKeys keys,
			CSharpCompilation compilation,
			INamedTypeSymbol documentedType,
			CancellationToken cancellationToken)
		{
			_cancellationToken = cancellationToken;
			_compilation = compilation;
			_documentedType = documentedType;
			_keys = keys;
		}

		/// <summary>
		/// Gets a cref as its author wrote it.
		/// </summary>
		/// <param name="cref">The attribute, whose cref doesn't refer to anything.</param>
		/// <returns>The text.</returns>
		public static string GetWrittenText(XAttribute cref)
		{
			return cref.Value.StartsWith("!:", StringComparison.Ordinal) ? cref.Value[2..] : cref.Value;
		}

		/// <summary>
		/// Adds everything that the crefs in a part of the answer refer to, in their order.
		/// </summary>
		/// <param name="comment">The comment, whose crefs are resolved. It has to be as the answer will have it.</param>
		public void AddMentioned(XElement comment)
		{
			foreach (XElement element in comment.Descendants())
			{
				if (element.Attribute("cref") is not XAttribute cref)
				{
					continue;
				}

				if (cref.Annotation<CrefTarget>() is CrefTarget target)
				{
					// An exception inside another element is only a part of the text there.
					if (element is not { Name.LocalName: "exception", Parent.Parent: null })
					{
						target.UseShortName();
					}

					_named[target] = true;
				}
				else if (cref.Annotation<UnresolvedCref>() is not null)
				{
					this.AddUnresolved(GetWrittenText(cref));
				}
			}
		}

		/// <summary>
		/// Adds a type or a member that a part of the answer comes from.
		/// </summary>
		/// <remarks>
		/// It gets a name that nothing else in the answer has, but isn't a reference unless the text mentions it too.
		/// </remarks>
		/// <param name="source">The type or the member.</param>
		public void AddSource(CrefTarget source)
		{
			source.UseShortName();
			_ = _named.TryAdd(source, false);
		}

		/// <summary>
		/// Gets the name of what a comment belongs to for a message.
		/// </summary>
		/// <param name="symbol">The type, the member, or the extension block.</param>
		/// <returns>
		/// The name with its namespace and the types of its parameters, or words that say which extension block it is.
		/// </returns>
		public string DescribeOwner(ISymbol symbol)
		{
			return symbol is INamedTypeSymbol { TypeKind: TypeKind.Extension }
				? "the extension block around the member"
				: this.GetTarget(symbol).FullName;
		}

		/// <summary>
		/// Finds out what the crefs in a comment refer to.
		/// </summary>
		/// <param name="compilation">
		/// The compilation that declares the documented symbol. If that is from a package or .NET, this is one that refers to it.
		/// </param>
		/// <param name="documented">The symbol that the comment belongs to, which can be an extension block.</param>
		/// <param name="comment">The XML that the compiler created from the comment, with the included files.</param>
		public void Resolve(CSharpCompilation compilation, ISymbol documented, XElement comment)
		{
			List<XAttribute>? crefs = null;
			foreach (XElement element in comment.DescendantsAndSelf())
			{
				if (element.Attribute("cref") is XAttribute cref)
				{
					crefs ??= [];
					crefs.Add(cref);
				}
			}

			if (crefs is null)
			{
				return;
			}

			if (compilation != _compilation)
			{
				// Compilations can share a syntax tree, but not its semantic model.
				_compilation = compilation;
				_model = null;
			}

			(List<XmlAttributeSyntax> sources, List<XmlNodeSyntax> includes) =
				GetWrittenParts(_compilation, documented, _cancellationToken);
			OneOrListOf<ISymbol>[]? symbols = includes.Count > 0 && crefs.Count != sources.Count
				? this.BindWithIncludes(documented, crefs, sources, includes)
				: this.Bind(crefs, sources);
			for (int i = 0; i < crefs.Count; i++)
			{
				this.SetTarget(documented, crefs[i], symbols is null ? default : symbols[i]);
			}
		}

		/// <summary>
		/// Gives everything that the answer names a name that nothing else in it has.
		/// </summary>
		public void ChooseNames()
		{
			if (_named.Count < 2)
			{
				return;
			}

			Dictionary<string, OneOrListOf<CrefTarget>> targetsByName = new(_named.Count, StringComparer.Ordinal);
			foreach (CrefTarget target in _named.Keys)
			{
				ref OneOrListOf<CrefTarget> targets = ref CollectionsMarshal.GetValueRefOrAddDefault(targetsByName, target.Name, out _);
				targets = targets.Add(target);
			}

			foreach (OneOrListOf<CrefTarget> targets in targetsByName.Values)
			{
				if (targets.Count > 1)
				{
					CrefTarget.Distinguish(targets);
				}
			}
		}

		/// <summary>
		/// Gets the types and members of the solution that the documentation refers to.
		/// </summary>
		/// <returns>
		/// The references, in the order that the documentation mentions them in, or <see langword="null"/> if there are none.
		/// </returns>
		public IReadOnlyList<DocumentationReference>? GetReferences()
		{
			List<DocumentationReference>? references = null;
			foreach ((CrefTarget target, bool isMentioned) in _named)
			{
				if (isMentioned && target.IsListed)
				{
					references ??= [];
					references.Add(new DocumentationReference(target.Name, target.Id, target.Candidates));
				}
			}

			return references;
		}

		/// <summary>
		/// Gets the instance that represents a type or a member, which all crefs to it share.
		/// </summary>
		/// <param name="symbol">The type or the member.</param>
		/// <returns>The instance.</returns>
		public CrefTarget GetTarget(ISymbol symbol)
		{
			SymbolKey key = _keys.Get(symbol);
			if (!_targets.TryGetValue(key, out CrefTarget? target))
			{
				ISymbol definition = symbol.OriginalDefinition;
				target = new CrefTarget(
					definition,
					key.DocumentationId,
					GetAcceptedId(key, definition),
					key.SourceFile ?? key.Project?.Path ?? definition.ContainingAssembly.Name,
					_documentedType);
				_targets.Add(key, target);
			}

			return target;
		}

		/// <summary>
		/// Gets the identity of a symbol if the tools accept it.
		/// </summary>
		/// <param name="key">What tells the symbol apart.</param>
		/// <param name="symbol">The symbol.</param>
		/// <returns>
		/// The identity, or <see langword="null"/> if the symbol is from outside the solution or the compiler added it, such as a
		/// constructor that a class doesn't declare.
		/// </returns>
		private static SymbolIdentity? GetAcceptedId(SymbolKey key, ISymbol symbol)
		{
			return key.Project is not null && (symbol is INamedTypeSymbol || IsWrittenInSource(symbol))
				? new SymbolIdentity(key.Project, key.DocumentationId, key.SourceFile)
				: null;
		}

		/// <summary>
		/// Gets what the compiler found for a cref.
		/// </summary>
		/// <param name="info">The answer of the semantic model.</param>
		/// <param name="id">The ID that the compiler put in place of the cref.</param>
		/// <returns>
		/// The definitions of every type or member that the cref can mean, or nothing if the ID is that of none of them.
		/// </returns>
		private static OneOrListOf<ISymbol> GetConfirmed(SymbolInfo info, string id)
		{
			OneOrListOf<ISymbol> symbols = default;
			bool isConfirmed = false;
			if (info.Symbol is ISymbol only)
			{
				Add(only);
			}
			else
			{
				foreach (ISymbol candidate in info.CandidateSymbols)
				{
					Add(candidate);
				}
			}

			return isConfirmed ? symbols : default;

			void Add(ISymbol symbol)
			{
				// Creating the ID of a symbol with type arguments from a cref can fail, and results only have definitions anyway.
				ISymbol definition = symbol.OriginalDefinition;
				if (IsTypeOrMember(definition))
				{
					symbols = symbols.Add(definition);
					isConfirmed |= definition.GetDocumentationCommentId() == id;
				}
			}
		}

		/// <summary>
		/// Determines whether a cref is the name of a type parameter that the documented symbol can use.
		/// </summary>
		/// <remarks>
		/// The compiler doesn't accept a cref to one, so the XML looks as if it didn't exist.
		/// </remarks>
		/// <param name="documented">The documented symbol.</param>
		/// <param name="name">The cref as it is written.</param>
		/// <returns><see langword="true"/> if it is; otherwise, <see langword="false"/>.</returns>
		private static bool IsTypeParameter(ISymbol documented, string name)
		{
			for (ISymbol? symbol = documented; symbol is not null; symbol = symbol.ContainingType)
			{
				ImmutableArray<ITypeParameterSymbol> typeParameters =
					(symbol as IMethodSymbol)?.TypeParameters ?? (symbol as INamedTypeSymbol)?.TypeParameters ?? [];
				foreach (ITypeParameterSymbol typeParameter in typeParameters)
				{
					if (typeParameter.Name == name)
					{
						return true;
					}
				}
			}

			return false;
		}

		/// <summary>
		/// Creates the syntax of a cref from its text, in the way that the compiler does it for an included file.
		/// </summary>
		/// <param name="text">The cref as it is written in the file.</param>
		/// <returns>The syntax, or <see langword="null"/> if it is an ID or the text can't be a cref.</returns>
		private static CrefSyntax? ParseCref(string text)
		{
			foreach (SyntaxTrivia trivia in SyntaxFactory.ParseLeadingTrivia($"/// <see cref=\"{text}\"/>"))
			{
				foreach (SyntaxNode node in trivia.GetStructure()?.DescendantNodes() ?? [])
				{
					if (node is XmlCrefAttributeSyntax attribute)
					{
						return attribute.Cref;
					}
				}
			}

			return null;
		}

		/// <summary>
		/// Adds a cref that doesn't refer to anything to those that the answer lists.
		/// </summary>
		/// <param name="cref">The cref as it is written.</param>
		private void AddUnresolved(string cref)
		{
			_unresolved ??= [];
			if (!_unresolved.Contains(cref))
			{
				_unresolved.Add(cref);
			}
		}

		/// <summary>
		/// Finds out what each cref refers to in a comment that doesn't get any from a file.
		/// </summary>
		/// <param name="crefs">The crefs in the XML.</param>
		/// <param name="sources">The crefs in the source.</param>
		/// <returns>
		/// The symbols for each cref, which are none if only its ID can tell, or <see langword="null"/> if that is the case for all.
		/// </returns>
		private OneOrListOf<ISymbol>[]? Bind(List<XAttribute> crefs, List<XmlAttributeSyntax> sources)
		{
			if (crefs.Count != sources.Count)
			{
				return null;
			}

			OneOrListOf<ISymbol>[] symbols = new OneOrListOf<ISymbol>[crefs.Count];
			for (int i = 0; i < symbols.Length; i++)
			{
				symbols[i] = this.BindSource(sources[i], crefs[i].Value);
			}

			return symbols;
		}

		/// <summary>
		/// Finds out what a cref from an included file refers to.
		/// </summary>
		/// <param name="model">The semantic model of the changed file that has the include.</param>
		/// <param name="position">The position of a cref in front of the include, because only crefs can be bound in its place.</param>
		/// <param name="text">The cref as it is written in the included file.</param>
		/// <param name="id">The ID that the compiler put in place of the cref.</param>
		/// <returns>The symbols in the original compilation, or nothing if only the ID can tell.</returns>
		private OneOrListOf<ISymbol> BindIncluded(SemanticModel model, int position, string text, string id)
		{
			if (ParseCref(text) is not CrefSyntax cref
				|| !model.TryGetSpeculativeSemanticModel(position, cref, out SemanticModel? speculative))
			{
				return default;
			}

			OneOrListOf<ISymbol> originals = default;
			foreach (ISymbol symbol in GetConfirmed(speculative.GetSymbolInfo(cref, _cancellationToken), id))
			{
				// For a file-local type, this only finds the one from the file with the same path.
				ISymbol? original = null;
				foreach (ISymbol similar in SymbolFinder.FindSimilarSymbols(symbol, _compilation, _cancellationToken))
				{
					original ??= similar;
				}

				if (original is null)
				{
					return default;
				}

				originals = originals.Add(original);
			}

			return originals;
		}

		/// <summary>
		/// Finds out what a cref in the source refers to.
		/// </summary>
		/// <param name="source">The attribute.</param>
		/// <param name="id">The ID that the compiler put in place of the cref.</param>
		/// <returns>The symbols, or nothing if only the ID can tell.</returns>
		private OneOrListOf<ISymbol> BindSource(XmlAttributeSyntax source, string id)
		{
			// A cref that is written as an ID is an ordinary attribute for the compiler, and !: stands for one that it can't resolve.
			if (source is not XmlCrefAttributeSyntax { Cref: CrefSyntax cref } || id.StartsWith("!:", StringComparison.Ordinal))
			{
				return default;
			}

			if (_model?.SyntaxTree != source.SyntaxTree)
			{
				_model = _compilation.GetSemanticModel(source.SyntaxTree);
			}

			return GetConfirmed(_model.GetSymbolInfo(cref, _cancellationToken), id);
		}

		/// <summary>
		/// Finds out what each cref refers to in a comment that gets some of them from included files.
		/// </summary>
		/// <remarks>
		/// <para>
		/// The XML doesn't show which crefs are from a file, and only has the ID of each, which hides that one is ambiguous. So this
		/// asks the compiler for the XML again, from a changed copy of the compilation: a cref in front of each include marks its
		/// place, and the elements from files have another attribute with the cref as it is written.
		/// </para>
		/// <para>
		/// This takes many times as long as everything else about an ordinary comment. Use it only if a comment needs it.
		/// </para>
		/// </remarks>
		/// <param name="documented">The symbol that the comment belongs to.</param>
		/// <param name="crefs">The crefs in the XML.</param>
		/// <param name="sources">The crefs in the source.</param>
		/// <param name="includes">The includes in the source, in the order of the XML.</param>
		/// <returns>
		/// The symbols for each cref, which are none if only its ID can tell, or <see langword="null"/> if that is the case for all.
		/// </returns>
		private OneOrListOf<ISymbol>[]? BindWithIncludes(
			ISymbol documented,
			List<XAttribute> crefs,
			List<XmlAttributeSyntax> sources,
			List<XmlNodeSyntax> includes)
		{
			if (_compilation.Options.XmlReferenceResolver is not SnapshotXmlResolver resolver)
			{
				return null;
			}

			(CSharpCompilation changed, (SyntaxTree Tree, int Position)[] places) = this.MarkIncludes(includes);
			changed = changed.WithOptions(changed.Options.WithXmlReferenceResolver(resolver.KeepCrefs()));
			string? xml = null;
			foreach (ISymbol same in SymbolFinder.FindSimilarSymbols(documented, changed, _cancellationToken))
			{
				xml ??= same.GetDocumentationCommentXml(expandIncludes: true, cancellationToken: _cancellationToken);
			}

			if (string.IsNullOrEmpty(xml) || DocumentationReader.Parse(xml) is not XElement comment)
			{
				return null;
			}

			OneOrListOf<ISymbol>[] symbols = new OneOrListOf<ISymbol>[crefs.Count];
			SemanticModel? model = null;
			int position = 0;
			int source = 0;
			int index = 0;
			foreach (XElement element in comment.DescendantsAndSelf())
			{
				if (element.Attribute("cref")?.Value is not string id)
				{
					continue;
				}

				if (id.StartsWith($"!:{PLACEHOLDER}", StringComparison.Ordinal))
				{
					(SyntaxTree tree, position) = places[int.Parse(id.AsSpan(PLACEHOLDER.Length + 2), CultureInfo.InvariantCulture)];
					model = model?.SyntaxTree == tree ? model : changed.GetSemanticModel(tree);

					continue;
				}

				// Apart from what was added, both have to be the same. If they aren't, nothing says which crefs belong together.
				string? written = element.Attribute(SnapshotXmlResolver.WrittenCref)?.Value;
				if (index == crefs.Count || crefs[index].Value != id || (written is null ? source == sources.Count : model is null))
				{
					return null;
				}

				symbols[index++] = written is null
					? this.BindSource(sources[source++], id)
					: this.BindIncluded(model!, position, written, id);
			}

			return index == crefs.Count && source == sources.Count ? symbols : null;
		}

		/// <summary>
		/// Gets the instance that represents an ambiguous cref, which all crefs with the same candidates share.
		/// </summary>
		/// <param name="definitions">The candidates.</param>
		/// <returns>The instance.</returns>
		private CrefTarget GetAmbiguousTarget(Dictionary<SymbolKey, ISymbol> definitions)
		{
			// The compiler's order depends on that of the files, which can be different each time that a solution is loaded.
			SymbolKey[] keys = [.. definitions.Keys];
			Array.Sort(keys, static (x, y) =>
			{
				int result = string.CompareOrdinal(x.DocumentationId, y.DocumentationId);
				if (result == 0)
				{
					result = string.CompareOrdinal(x.Project?.ToString(), y.Project?.ToString());
				}

				return result != 0 ? result : string.CompareOrdinal(x.SourceFile, y.SourceFile);
			});

			foreach ((SymbolKey[] known, CrefTarget knownTarget) in _ambiguous)
			{
				if (known.AsSpan().SequenceEqual(keys))
				{
					return knownTarget;
				}
			}

			ISymbol[] symbols = new ISymbol[keys.Length];
			ReferenceCandidate[] candidates = new ReferenceCandidate[keys.Length];
			bool isInSolution = false;
			for (int i = 0; i < keys.Length; i++)
			{
				symbols[i] = definitions[keys[i]];
				SymbolIdentity? id = GetAcceptedId(keys[i], symbols[i]);
				candidates[i] = new ReferenceCandidate(id, id is null ? keys[i].DocumentationId : null);
				isInSolution |= id is not null;
			}

			CrefTarget target = new(symbols, candidates, isInSolution, _documentedType);
			_ambiguous.Add((keys, target));

			return target;
		}

		/// <summary>
		/// Gets the instance that represents what a cref refers to, which all crefs with the same meaning share.
		/// </summary>
		/// <param name="symbols">The definitions of everything that the cref can mean, of which there is at least one.</param>
		/// <returns>The instance.</returns>
		private CrefTarget GetTarget(OneOrListOf<ISymbol> symbols)
		{
			if (symbols.Count > 1)
			{
				// Members of an interface with different type arguments can have the same definition.
				Dictionary<SymbolKey, ISymbol> definitions = new(symbols.Count);
				foreach (ISymbol symbol in symbols)
				{
					_ = definitions.TryAdd(_keys.Get(symbol), symbol.OriginalDefinition);
				}

				if (definitions.Count > 1)
				{
					return this.GetAmbiguousTarget(definitions);
				}
			}

			foreach (ISymbol symbol in symbols)
			{
				return this.GetTarget(symbol);
			}

			throw new UnreachableException();
		}

		/// <summary>
		/// Creates a copy of the compilation with a cref in front of each include, whose number is that of the include.
		/// </summary>
		/// <param name="includes">The includes. Those in the same file follow each other, from its start to its end.</param>
		/// <returns>The copy, and the place of each of these crefs in it.</returns>
		private (CSharpCompilation Changed, (SyntaxTree Tree, int Position)[] Places) MarkIncludes(List<XmlNodeSyntax> includes)
		{
			const string START = $"<see cref=\"{PLACEHOLDER}";

			CSharpCompilation changed = _compilation;
			(SyntaxTree Tree, int Position)[] places = new (SyntaxTree Tree, int Position)[includes.Count];
			for (int first = 0, next = 0; first < places.Length; first = next)
			{
				SyntaxTree tree = includes[first].SyntaxTree;
				List<TextChange> changes = [];
				int added = 0;
				for (; next < places.Length && includes[next].SyntaxTree == tree; next++)
				{
					int start = includes[next].SpanStart;
					string marker = string.Create(CultureInfo.InvariantCulture, $"{START}{next}\"/>");
					changes.Add(new TextChange(new TextSpan(start, 0), marker));
					places[next].Position = start + added + START.Length;
					added += marker.Length;
				}

				SyntaxTree changedTree = tree.WithChangedText(tree.GetText(_cancellationToken).WithChanges(changes));
				changed = changed.ReplaceSyntaxTree(tree, changedTree);
				for (int i = first; i < next; i++)
				{
					places[i].Tree = changedTree;
				}
			}

			return (changed, places);
		}

		/// <summary>
		/// Connects a cref in the XML with what it refers to.
		/// </summary>
		/// <param name="documented">The symbol that the comment belongs to.</param>
		/// <param name="cref">
		/// The attribute, which gets an annotation unless the cref is about something else, such as a namespace.
		/// </param>
		/// <param name="symbols">Everything that the cref can mean, or nothing if only its ID can tell.</param>
		private void SetTarget(ISymbol documented, XAttribute cref, OneOrListOf<ISymbol> symbols)
		{
			string id = cref.Value;
			if (symbols.Count == 0)
			{
				if (id.StartsWith("!:", StringComparison.Ordinal))
				{
					if (id.Length > 2 && !IsTypeParameter(documented, id[2..]))
					{
						cref.AddAnnotation(UnresolvedCref.Instance);
					}

					return;
				}

				// No tool is about namespaces, and other tools have IDs of their own that the compiler doesn't know.
				if (!IsSymbolId(id))
				{
					return;
				}

				symbols = FindById(_compilation, id);
				if (symbols.Count == 0)
				{
					// The compiler of a package did resolve the cref. The project just doesn't refer to what it means.
					if (!documented.DeclaringSyntaxReferences.IsEmpty)
					{
						cref.AddAnnotation(UnresolvedCref.Instance);
					}

					return;
				}
			}

			cref.AddAnnotation(this.GetTarget(symbols));
		}

		/// <summary>
		/// Represents the annotation of a cref that doesn't refer to anything.
		/// </summary>
		private sealed class UnresolvedCref
		{
			/// <summary>
			/// Gets the only instance, because the attribute says everything else.
			/// </summary>
			/// <value>The instance.</value>
			public static UnresolvedCref Instance { get; } = new();

			/// <summary>
			/// Initializes a new <see cref="UnresolvedCref"/> instance.
			/// </summary>
			private UnresolvedCref()
			{
			}
		}
	}
}
