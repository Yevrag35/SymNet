using System.ComponentModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using SymNet.Analysis;

namespace SymNet.Mcp;

/// <summary>
/// Provides the MCP tools that answer questions about the solution that the server was started with.
/// </summary>
/// <remarks>
/// The descriptions in the attributes are sent to the client. They are what a model reads to choose a tool and fill in
/// its arguments.
/// </remarks>
public sealed partial class SolutionTools
{
	/// <summary>
	/// The guidance that a client receives about the server as a whole when it connects.
	/// </summary>
	public const string ServerInstructions = """
		SymNet answers questions about one .NET solution from the C# compiler's own view of the code. Prefer it to text
		search for finding types, members, interface implementations, derived classes, and references. Start with
		find_types, or with find_members when you know the name of a member but not its type, then pass the id of a result
		to the other tools. get_documentation returns what the author wrote about a type or a member, including what it inherits,
		with the ids of what that refers to, so there is no need to open its file for that.
		Results describe the source as it was when the solution was last loaded. It is never reloaded without a call to
		reload_solution, which loads the current files. Every answer has a freshness when it can be outdated: Stale means that
		files the solution was loaded from have changed, PossiblyStale that files have changed that might belong to it, such
		as a new source file, and Unverified that some files couldn't be checked. Call reload_solution then, and ask again.
		list_projects lists the files. An answer without freshness means that no change was detected, not that there is none.
		A location whose isSourceGenerated is true was written by a source generator: its file usually isn't on disk, so
		don't try to open or edit it. When loadProblemCount isn't zero, results can be incomplete, and list_projects says why.
		Zero means that no problem was detected while loading. It doesn't mean that the solution compiles, so build it to
		find that out.
		""";

	private readonly SolutionHost _host;

	/// <summary>
	/// Gets the options that convert arguments and results to and from JSON.
	/// </summary>
	/// <remarks>
	/// The default encoder escapes characters such as <c>&lt;</c> and <c>`</c>, which makes generic names hard to read
	/// and IDs hard to copy. That only protects JSON embedded in HTML, and results are never used that way.
	/// </remarks>
	/// <value>The options to register the tools with.</value>
	public static JsonSerializerOptions SerializerOptions { get; } = CreateSerializerOptions();

	/// <summary>
	/// Initializes a new <see cref="SolutionTools"/> instance that queries the specified host.
	/// </summary>
	/// <param name="host">The host of the solution to query.</param>
	public SolutionTools(SolutionHost host)
	{
		_host = host;
	}

	/// <summary>
	/// Finds the types that implement an interface or derive from a class.
	/// </summary>
	/// <param name="typeId">The identity of the interface or the class.</param>
	/// <param name="directOnly">
	/// <see langword="true"/> to return only the types whose own declaration names the interface or the class; otherwise,
	/// <see langword="false"/>.
	/// </param>
	/// <param name="maxResults">The highest number of types to return.</param>
	/// <param name="cancellationToken">The token that cancels the call.</param>
	/// <returns>
	/// The interface or the class, and the types that implement it or derive from it, with how each of them does.
	/// </returns>
	/// <exception cref="McpException">
	/// Thrown when the solution can't be loaded, the identity isn't that of an interface or a class in it, or an argument isn't
	/// valid.
	/// </exception>
	[McpServerTool(Name = "find_implementations", ReadOnly = true, OpenWorld = false)]
	[Description("""
		Finds the classes and structs that implement an interface, or the classes that derive from a class, at any depth.
		The solution has to declare the interface or class. For each result, isDirect says whether its own declaration
		names the requested type, and inheritedFrom lists the base class and interfaces in that declaration that also
		bring it in. A derived class that isn't direct has only its immediate base class there. Direct results come first.
		totalImplementations and totalDirect always count everything in the solution, whatever directOnly and maxResults
		are. The search covers one target framework of the requested type's project and the projects that reference it.
		For another target framework, call this again with that framework's id.
		""")]
	public Task<ImplementationsResult> FindImplementationsAsync(
		[Description("The id object of an interface or a class, copied unchanged from a find_types or find_implementations result.")] SymbolIdentity typeId,
		CancellationToken cancellationToken,
		[Description("Whether to return only the types whose own declaration names the requested type. This leaves out types that get it from a base class or through another interface, which totalImplementations still counts.")] bool directOnly = false,
		[Description("The highest number of types to return. Compare totalImplementations, or totalDirect if directOnly is true, to see whether any were left out.")] int maxResults = 50)
	{
		return _host.QueryAsync<FindImplementationsQuery, ImplementationsResult>(
			new(typeId, directOnly, maxResults),
			cancellationToken);
	}

	/// <summary>
	/// Finds members by name, whatever type declares them.
	/// </summary>
	/// <param name="name">The text that the member's name must contain.</param>
	/// <param name="kind">The only kind of member to find, or <see langword="null"/> to find every kind.</param>
	/// <param name="maxResults">The highest number of members to return.</param>
	/// <param name="cancellationToken">The token that cancels the call.</param>
	/// <returns>The matching members.</returns>
	/// <exception cref="McpException">Thrown when the solution can't be loaded or an argument isn't valid.</exception>
	[McpServerTool(Name = "find_members", ReadOnly = true, OpenWorld = false)]
	[Description("""
		Finds the members declared in the solution whose name contains the given text, ignoring case, when you don't know
		which type declares them. Exact matches come first, and totalExactMatches says how many there are. Unrelated types
		can declare the same name, and a type can have several overloads, so choose by containingType and signature. Each
		result has an id that find_references and get_documentation accept unchanged. A member in a project that targets
		several frameworks appears once for each. Constructors have the name of their type. Indexers are found as this or
		Item, and operators by symbol or metadata name, such as + or op_Addition. Inherited members, members that the
		compiler adds, and members of NuGet packages and the .NET libraries aren't included. For nested types, use find_types.
		""")]
	public Task<MemberSearchResult> FindMembersAsync(
		[Description("All or part of the member's simple name, without its type, interface, parameters, or type parameters.")] string name,
		CancellationToken cancellationToken,
		[Description("The only kind of member to find. Method includes explicit interface implementations and finalizers, Property includes indexers, Operator includes conversions, and Field includes constants and enum members.")] MemberKind? kind = null,
		[Description("The highest number of members to return. Compare totalMatches to see whether any were left out.")] int maxResults = 50)
	{
		return _host.QueryAsync<FindMembersQuery, MemberSearchResult>(new(name, kind, maxResults), cancellationToken);
	}

	/// <summary>
	/// Finds the places that refer to a type or a member.
	/// </summary>
	/// <param name="symbolId">The identity of the type or the member.</param>
	/// <param name="maxResults">The highest number of references, and of unresolved uses, to return.</param>
	/// <param name="includeUnresolved">
	/// <see langword="true"/> to also look for uses of the name that the compiler can't resolve; otherwise,
	/// <see langword="false"/>.
	/// </param>
	/// <param name="cancellationToken">The token that cancels the call.</param>
	/// <returns>The references, and the members that are related to the member through inheritance.</returns>
	/// <exception cref="McpException">
	/// Thrown when the solution can't be loaded, the identity isn't that of a type or member in it, or an argument isn't
	/// valid.
	/// </exception>
	[McpServerTool(Name = "find_references", ReadOnly = true, OpenWorld = false)]
	[Description("""
		Finds the places in the solution that refer to a type or a member, grouped by project, file, and container, which
		is the member or type around them. To ask about a container or a related member, combine its project and
		documentationId, and its sourceFile if it has one, into an id object. Each reference has the line of source and
		its usage, such as Call, Read, Write, ReadWrite, Create, BaseType, or ParameterType. These appear only when they
		are true: isImplicit marks a use that the source doesn't name, such as Dispose in a using statement or Slice in
		items[1..3], and isCandidate marks code with an error that might refer to something else.
		The usage PatternDependency is neither a read nor a call. The compiler chose the member so that an index, a range, or
		a list pattern works there, but the code doesn't call it, such as Length in items[1..3]. Look at these places before
		you remove or change the member. They can stop compiling, or use another member that fits, such as Count, instead.
		Only references to exactly this symbol are included. For a member, relatedMembers lists what it implements or
		overrides, and what implements or overrides it. Those without a project are declared outside the solution. A call
		to a member that it implements or overrides can also run this one, so call this again with the ids of those members
		to find such calls. The search covers one target framework of the symbol's project and the projects that reference
		it.
		Code that doesn't compile can hide references. Set includeUnresolved to true to also list the places that use the
		same name without the compiler knowing what it refers to. Text in strings, uses through reflection, and crefs in XML
		files that documentation includes are never found.
		""")]
	public Task<ReferencesResult> FindReferencesAsync(
		[Description("The id object of a type or a member, copied unchanged from another result. For a member from get_type_members, replace the documentationId in the id object of its type with that of the member.")] SymbolIdentity symbolId,
		CancellationToken cancellationToken,
		[Description("The highest number of references, and of unresolved uses, to return. Compare the totals to see whether any were left out.")] int maxResults = 50,
		[Description("Whether to also look for uses of the name that the compiler can't resolve. This takes longer.")] bool includeUnresolved = false)
	{
		return _host.QueryAsync<FindReferencesQuery, ReferencesResult>(
			new(symbolId, maxResults, includeUnresolved),
			cancellationToken);
	}

	/// <summary>
	/// Finds types by name.
	/// </summary>
	/// <param name="name">The text that the type's name must contain.</param>
	/// <param name="exactOnly">
	/// <see langword="true"/> to find only the types whose whole name is the text; otherwise, <see langword="false"/>.
	/// </param>
	/// <param name="maxResults">The highest number of types to return.</param>
	/// <param name="cancellationToken">The token that cancels the call.</param>
	/// <returns>The matching types.</returns>
	/// <exception cref="McpException">Thrown when the solution can't be loaded or an argument isn't valid.</exception>
	[McpServerTool(Name = "find_types", ReadOnly = true, OpenWorld = false)]
	[Description("""
		Finds the types declared in the solution whose name contains the given text, ignoring case. Exact matches come
		first, and totalExactMatches says how many there are. If you know the whole name, set exactOnly to true to leave
		out the longer names that contain it. Each result has an id that the other tools accept. A type in a project that
		targets several frameworks appears once for each, because conditional compilation can give each one different
		members. Types from NuGet packages and the .NET libraries aren't included.
		""")]
	public Task<TypeSearchResult> FindTypesAsync(
		[Description("All or part of the type's simple name, without its namespace or type parameters.")] string name,
		CancellationToken cancellationToken,
		[Description("Whether to find only the types whose whole simple name is the given text, still ignoring case. The totals then count only those.")] bool exactOnly = false,
		[Description("The highest number of types to return. Compare totalMatches to see whether any were left out.")] int maxResults = 50)
	{
		return _host.QueryAsync<FindTypesQuery, TypeSearchResult>(new(name, exactOnly, maxResults), cancellationToken);
	}

	/// <summary>
	/// Gets what the documentation comment of a type or a member says, and what it inherits.
	/// </summary>
	/// <param name="symbolId">The identity of the type or the member.</param>
	/// <param name="includeXml">
	/// <see langword="true"/> to also return the XML of the comment, or its source text if the compiler ignores it; otherwise,
	/// <see langword="false"/>.
	/// </param>
	/// <param name="cancellationToken">The token that cancels the call.</param>
	/// <returns>The documentation, which is also a result if there is none.</returns>
	/// <exception cref="McpException">
	/// Thrown when the solution can't be loaded, or the identity isn't that of a type or member in it.
	/// </exception>
	[McpServerTool(Name = "get_documentation", ReadOnly = true, OpenWorld = false)]
	[Description("""
		Gets the XML documentation comment of a type or a member as plain text, divided into summary, remarks, parameters,
		exceptions, safety, and so on. An answer without documentation means that there is no comment, or an empty one, and nothing
		to inherit, unless problems or conflictingDocumentation says something else. For a member of an extension block,
		extensionBlock has the comment of the block, which describes the receiver. other has custom elements and text outside every
		element.
		Documentation that the comment includes from an XML file is part of the answer, and problems says if it couldn't be
		included.
		If the comment has an inheritdoc, the answer has what that stands for, with the parameter names and type arguments of the
		type or member that you asked about. inheritedFrom lists the types and members that the text was written for, each with
		the elements that come from it, in whole or in part. One without an id is from .NET or a NuGet package. Everything else is
		from the comment itself. If a source has an element too that the comment or a nearer source already has, its text is left
		out, and omittedElements of that source names it. It can be a part of the contract that the answer doesn't have, such as
		the remarks of an interface, so ask about the id of the source when that matters. An inheritdoc with a path, or inside
		another element, only adds what it asks for, and always adds that. When several interfaces could be meant and disagree,
		nothing is inherited from them, and conflictingDocumentation has what each one says. Don't treat any of those as the
		contract without looking at the code. problems says why an inheritdoc adds nothing.
		A member without a comment gets the documentation of what it overrides or implements. isImplicit marks every source of
		that, and means that nobody wrote that the text holds for this member. Its behavior can differ, so look at the code when
		that matters. A type or a constructor without a comment inherits nothing.
		references lists the types and members of the solution that the text names, each with an id that the other tools accept
		unchanged. If a name is ambiguous, it has candidates instead of an id, because nothing says which one the author meant.
		What .NET and NuGet packages declare, and members that the compiler adds, are only named in the text and never listed.
		unresolvedReferences has names that the compiler can't resolve. They are usually mistakes in the comment, so don't
		search for them.
		Documentation says what the author intended, and the code can differ from it.
		""")]
	public Task<DocumentationResult> GetDocumentationAsync(
		[Description("The id object of a type or a member, copied unchanged from another result. For a member from get_type_members, replace the documentationId in the id object of its type with that of the member.")] SymbolIdentity symbolId,
		CancellationToken cancellationToken,
		[Description("Whether to also return the comment as XML, for when the plain text isn't enough, such as to see its markup. If the compiler ignores the comment because its XML is malformed, this returns the source text of every part of it instead, which shows what to fix.")] bool includeXml = false)
	{
		return _host.QueryAsync<GetDocumentationQuery, DocumentationResult>(new(symbolId, includeXml), cancellationToken);
	}

	/// <summary>
	/// Gets the members that a type declares.
	/// </summary>
	/// <param name="typeId">The type's identity.</param>
	/// <param name="cancellationToken">The token that cancels the call.</param>
	/// <returns>The type and its members.</returns>
	/// <exception cref="McpException">
	/// Thrown when the solution can't be loaded, or the identity isn't that of a type in it.
	/// </exception>
	[McpServerTool(Name = "get_type_members", ReadOnly = true, OpenWorld = false)]
	[Description("""
		Gets the members that a type declares in source, with their signatures and locations. Inherited members and
		members that the compiler adds aren't included. A partial member lists the location of its declaration first,
		and then that of its implementation.
		""")]
	public Task<TypeMembersResult> GetTypeMembersAsync(
		[Description("The type's id object, copied unchanged from a find_types or find_implementations result.")] SymbolIdentity typeId,
		CancellationToken cancellationToken)
	{
		return _host.QueryAsync<GetTypeMembersQuery, TypeMembersResult>(new(typeId), cancellationToken);
	}

	/// <summary>
	/// Lists the projects of the solution.
	/// </summary>
	/// <param name="cancellationToken">The token that cancels the call.</param>
	/// <returns>
	/// The projects, the problems and warnings found while loading them, and the files that have changed since.
	/// </returns>
	/// <exception cref="McpException">Thrown when the solution can't be loaded.</exception>
	[McpServerTool(Name = "list_projects", ReadOnly = true, OpenWorld = false)]
	[Description("""
		Lists the projects of the loaded .NET solution, with their assemblies and project references. A project that
		targets several frameworks appears once for each, because conditional compilation can make them differ.
		Also reports loadProblems: when there are any, results from every tool can be incomplete. When there are none, no
		problem was detected, but the solution can still have compile errors, mostly inside method bodies. The
		loadWarnings came up while loading but don't make results incomplete by themselves.
		When freshness is present, results from every tool can be outdated, and fileChanges lists the first files that were
		added, deleted, or modified since loading, with totalChanges counting all of them. Changes stay listed until
		reload_solution is called, even if they are undone. isPossible marks those that only matter if the solution includes
		the file, such as a new source file. unverified lists what couldn't be checked.
		""")]
	public Task<SolutionOverview> ListProjectsAsync(CancellationToken cancellationToken)
	{
		return _host.QueryAsync<ListProjectsQuery, SolutionOverview>(default, cancellationToken);
	}

	/// <summary>
	/// Loads the solution again from disk.
	/// </summary>
	/// <param name="cancellationToken">The token that cancels the call.</param>
	/// <returns>The projects, and the problems and warnings found while loading them.</returns>
	/// <exception cref="McpException">Thrown when the solution can't be loaded.</exception>
	[McpServerTool(Name = "reload_solution", Destructive = false, Idempotent = true, OpenWorld = false)]
	[Description("""
		Loads the solution again from disk. The other tools answer from the source as it was when the solution was last
		loaded, so call this after source or project files change and before relying on their results, or when an answer has
		a freshness. Build the solution first if one of its own source generators changed. The new load replaces the old one
		and everything that was known about changed files. If it fails, the old one stays in use. IDs stay valid as long as
		what they identify still exists. Returns the same information as list_projects.
		""")]
	public async Task<SolutionOverview> ReloadSolutionAsync(CancellationToken cancellationToken)
	{
		try
		{
			await _host.ReloadAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (AnalysisException exception)
		{
			throw CreateMcpException(exception);
		}

		return await this.ListProjectsAsync(cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Creates the exception that passes the message of an expected failure on to the client.
	/// </summary>
	/// <remarks>
	/// The MCP SDK only shows the client the message of an <see cref="McpException"/>. It replaces the message of any
	/// other exception with generic text.
	/// </remarks>
	/// <param name="exception">The failure.</param>
	/// <returns>The exception to throw.</returns>
	private static McpException CreateMcpException(AnalysisException exception)
	{
		return new McpException(exception.Message, exception);
	}

	/// <summary>
	/// Creates the options that convert arguments and results to and from JSON.
	/// </summary>
	/// <returns>The options.</returns>
	private static JsonSerializerOptions CreateSerializerOptions()
	{
		JsonSerializerOptions options = new(McpJsonUtilities.DefaultOptions)
		{
			DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
			Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
		};

		// The SDK's options have a converter for every enum, which replaces the one that an enum names in its attribute.
		// The first converter that fits is used.
		options.Converters.Insert(0, new ReferenceUsageConverter());

		return options;
	}
}
