using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SymNet.Analysis;

public static partial class SolutionQueries
{
	/// <summary>
	/// Finds out which includes in the comments of one answer the compiler couldn't replace, and where they are in the source.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The XML of a comment only has the file and the path of such an include. The file is relative to the folder of the source, and
	/// the parts of a partial type can be in different folders. So neither the XML nor the type says which include it is.
	/// </para>
	/// <para>
	/// If not all of them failed, this asks the compiler about each one on its own. What it returns for them has the same failed
	/// includes in the same order as the whole comment, because the compiler replaces each include where it is.
	/// </para>
	/// </remarks>
	private sealed class IncludeLocator
	{
		/// <summary>
		/// The start of an XML comment, which the compiler puts in the place of an include that it can't replace.
		/// </summary>
		private const string COMMENT = "<!--";

		private static readonly CSharpParseOptions s_parseOptions = new(documentationMode: DocumentationMode.Parse);

		private readonly CancellationToken _cancellationToken;
		private readonly CrefResolver _crefs;
		private readonly SymbolKeys _keys;
		private readonly LoadedSolution _loaded;

		// Where the compiler looks for a file depends on the folder of the source, and on the project, because a file can be in several.
		private Dictionary<
			(string Include, string? Folder, XmlReferenceResolver? Resolver),
			(List<XElement> Failed, bool IsMissing)>? _expanded;

		/// <summary>
		/// Initializes a new <see cref="IncludeLocator"/> instance for an answer.
		/// </summary>
		/// <param name="loaded">The solution.</param>
		/// <param name="keys">The identities of the symbols that the query knows.</param>
		/// <param name="crefs">What names the comment for an include whose place can't be found.</param>
		/// <param name="cancellationToken">The token that cancels the query.</param>
		public IncludeLocator(LoadedSolution loaded, SymbolKeys keys, CrefResolver crefs, CancellationToken cancellationToken)
		{
			_cancellationToken = cancellationToken;
			_crefs = crefs;
			_keys = keys;
			_loaded = loaded;
		}

		/// <summary>
		/// Adds a <see cref="WrittenElement"/> to each include that is still in a comment, and finds those that are gone.
		/// </summary>
		/// <param name="compilation">The compilation that declares the documented symbol, if the solution does.</param>
		/// <param name="comment">The comment. Nothing happens if there is none or the compiler ignores it.</param>
		/// <returns>
		/// A problem for each include that the compiler removed without putting anything in its place, or <see langword="null"/> if
		/// there is none. An include that is still in the comment becomes a problem when <see cref="DocumentationReader"/> reads it.
		/// </returns>
		public List<string>? Locate(CSharpCompilation compilation, DocumentationComment comment)
		{
			if (comment is not { Xml: string xml, Content: XElement content }
				|| !(xml.Contains(COMMENT, StringComparison.Ordinal) || xml.Contains("<include", StringComparison.Ordinal)))
			{
				return null;
			}

			List<XElement> failed = GetIncludes(content);
			string original = comment.Symbol.GetDocumentationCommentXml(cancellationToken: _cancellationToken)!;
			bool isMissing = IsIncludeMissing(xml, original);
			if (failed.Count == 0 && !isMissing)
			{
				return null;
			}

			List<string>? problems = null;
			string[] places = new string[failed.Count];
			if (!this.TryFindPlaces(compilation, comment.Symbol, original, failed, isMissing, places, ref problems))
			{
				string owner = $"the comment of {_crefs.DescribeOwner(comment.Symbol)}";
				Array.Fill(places, owner);
				problems = isMissing
					? [$"Documentation couldn't be included in {owner}, because a path selects something other than elements."]
					: null;
			}

			object key = _keys.Get(comment.Symbol);
			for (int i = 0; i < places.Length; i++)
			{
				failed[i].AddAnnotation(new WrittenElement(key, "include", i) { Place = places[i] });
			}

			return problems;
		}

		/// <summary>
		/// Determines whether two includes name the same file and path.
		/// </summary>
		/// <param name="first">The first include.</param>
		/// <param name="second">The second include.</param>
		/// <returns>
		/// <see langword="true"/> if they do, which means the same file only if both are in the same folder; otherwise,
		/// <see langword="false"/>.
		/// </returns>
		private static bool AreSame(XElement first, XElement second)
		{
			return first.Attribute("file")?.Value == second.Attribute("file")?.Value
				&& first.Attribute("path")?.Value == second.Attribute("path")?.Value;
		}

		/// <summary>
		/// Determines whether each failed include is one that is in the source.
		/// </summary>
		/// <param name="failed">The includes that failed.</param>
		/// <param name="written">The includes in the source.</param>
		/// <returns>
		/// <see langword="true"/> if all of them failed, and nothing else did; otherwise, <see langword="false"/>.
		/// </returns>
		private static bool AreSame(List<XElement> failed, List<XElement> written)
		{
			bool areSame = failed.Count == written.Count;
			for (int i = 0; areSame && i < failed.Count; i++)
			{
				areSame = AreSame(failed[i], written[i]);
			}

			return areSame;
		}

		/// <summary>
		/// Gets every include in a comment.
		/// </summary>
		/// <param name="comment">The comment.</param>
		/// <returns>The elements in their order.</returns>
		private static List<XElement> GetIncludes(XElement comment)
		{
			List<XElement> includes = [];
			foreach (XElement element in comment.Descendants())
			{
				if (element.Name.LocalName == "include")
				{
					includes.Add(element);
				}
			}

			return includes;
		}

		/// <summary>
		/// Determines whether the compiler removed an include from a comment without putting anything in its place.
		/// </summary>
		/// <remarks>
		/// It does that if the path of the include selects something other than elements. An XML comment is then all that is left.
		/// Every other include that fails has such a comment in front of it. The comments of the included files themselves are never in
		/// the XML.
		/// </remarks>
		/// <param name="xml">The XML of the comment, with the included files.</param>
		/// <param name="original">The XML without them.</param>
		/// <returns><see langword="true"/> if an include is missing; otherwise, <see langword="false"/>.</returns>
		private static bool IsIncludeMissing(string xml, string original)
		{
			return xml.AsSpan().Count(COMMENT) - original.AsSpan().Count(COMMENT) > xml.AsSpan().Count("--><include");
		}

		/// <summary>
		/// Asks the compiler what an include stands for.
		/// </summary>
		/// <param name="compilation">The compilation of the comment.</param>
		/// <param name="include">The include without its content.</param>
		/// <param name="sourceFile">The path of the source file that has it.</param>
		/// <returns>
		/// The includes that failed, which are the one itself or those in the included file that it needs, and whether the compiler
		/// removed it.
		/// </returns>
		private (List<XElement> Failed, bool IsMissing) Expand(CSharpCompilation compilation, string include, string sourceFile)
		{
			XmlReferenceResolver? resolver = compilation.Options.XmlReferenceResolver;
			(string, string?, XmlReferenceResolver?) key = (include, Path.GetDirectoryName(sourceFile), resolver);
			_expanded ??= [];
			if (!_expanded.TryGetValue(key, out (List<XElement> Failed, bool IsMissing) expanded))
			{
				SyntaxTree tree = CSharpSyntaxTree.ParseText(
					$"/// {include}\nclass C;",
					s_parseOptions,
					sourceFile,
					cancellationToken: _cancellationToken);
				CSharpCompilation single = CSharpCompilation.Create(
					"Include",
					[tree],
					options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, xmlReferenceResolver: resolver));
				string xml = SnapshotXmlResolver.RestoreIncludes(single.GetTypeByMetadataName("C")!.GetDocumentationCommentXml(
					expandIncludes: true,
					cancellationToken: _cancellationToken)!);
				expanded = (
					DocumentationReader.Parse(xml) is XElement comment ? GetIncludes(comment) : [],
					IsIncludeMissing(xml, original: ""));
				_expanded.Add(key, expanded);
			}

			return expanded;
		}

		/// <summary>
		/// Finds the place of each include that failed.
		/// </summary>
		/// <param name="compilation">The compilation that declares the documented symbol, if the solution does.</param>
		/// <param name="documented">The symbol that the comment belongs to.</param>
		/// <param name="original">The XML of the comment without the included files.</param>
		/// <param name="failed">The includes that are still in the comment.</param>
		/// <param name="isMissing">Whether the compiler removed others.</param>
		/// <param name="places">Gets the place of each of <paramref name="failed"/>.</param>
		/// <param name="problems">The list to add a problem to for each include that was removed.</param>
		/// <returns>
		/// <see langword="true"/> if all of them were found; otherwise, <see langword="false"/>, which is the case for a comment from a
		/// package or .NET.
		/// </returns>
		private bool TryFindPlaces(
			CSharpCompilation compilation,
			ISymbol documented,
			string original,
			List<XElement> failed,
			bool isMissing,
			string[] places,
			ref List<string>? problems)
		{
			if (documented.DeclaringSyntaxReferences.IsEmpty || DocumentationReader.Parse(original) is not XElement comment)
			{
				return false;
			}

			List<XElement> written = GetIncludes(comment);
			List<XmlNodeSyntax> sources = GetWrittenParts(compilation, documented, _cancellationToken).Includes;
			if (written.Count != sources.Count)
			{
				return false;
			}

			int found = 0;
			bool haveAllFailed = !isMissing && AreSame(failed, written);
			for (int i = 0; i < sources.Count; i++)
			{
				SyntaxTree tree = sources[i].SyntaxTree;
				int line = tree.GetLineSpan(sources[i].Span, _cancellationToken).StartLinePosition.Line + 1;
				string place = $"'{_loaded.GetFile(tree).Path}' (line {line})";
				if (haveAllFailed)
				{
					places[i] = place;
					continue;
				}

				XElement include = new("include", written[i].Attributes());
				(List<XElement> needed, bool isGone) =
					this.Expand(compilation, include.ToString(SaveOptions.DisableFormatting), tree.FilePath);
				if (isGone)
				{
					problems ??= [];
					problems.Add(
						$"The documentation at '{written[i].Attribute("path")?.Value}' in the file '{written[i].Attribute("file")?.Value}' "
							+ $"couldn't be included in {place}, because the path selects something other than elements.");
				}

				foreach (XElement inner in needed)
				{
					if (found == failed.Count || !AreSame(inner, failed[found]))
					{
						return false;
					}

					// What is in an included file is relative to the folder of that file, and not to the one of the source.
					places[found++] = AreSame(inner, include) ? place : $"a file that {place} includes";
				}
			}

			return haveAllFailed || (found == failed.Count && isMissing == problems is not null);
		}
	}
}
