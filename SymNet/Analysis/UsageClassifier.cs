using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Operations;

namespace SymNet.Analysis;

/// <summary>
/// Determines what code does with a type or a member where it refers to it.
/// </summary>
internal static class UsageClassifier
{
	/// <summary>
	/// Gets the usage of an indexer at a reference to it that Roslyn didn't find.
	/// </summary>
	/// <param name="arguments">The brackets of the indexer.</param>
	/// <returns>The usage.</returns>
	public static ReferenceUsage GetIndexerUsage(BracketedArgumentListSyntax arguments)
	{
		SyntaxNode name = GetQualifiedName(arguments);
		SyntaxNode target = name;
		while (target.Parent is ArgumentSyntax { Parent: TupleExpressionSyntax tuple })
		{
			target = tuple;
		}

		// This is what Roslyn finds out about a reference of its own, as far as it is possible for an indexer.
		bool isWritten = target.Parent switch
		{
			ArgumentSyntax argument => argument.RefKindKeyword.Kind() is SyntaxKind.OutKeyword or SyntaxKind.RefKeyword,
			AssignmentExpressionSyntax assignment => assignment.Left == target,
			PostfixUnaryExpressionSyntax or PrefixUnaryExpressionSyntax => target.Parent.Kind()
				is SyntaxKind.PostDecrementExpression or SyntaxKind.PostIncrementExpression
				or SyntaxKind.PreDecrementExpression or SyntaxKind.PreIncrementExpression,
			RefExpressionSyntax => true,
			_ => false,
		};

		return GetValueUsage(name, isWritten);
	}

	/// <summary>
	/// Gets the usage of a type or a member at a reference to it.
	/// </summary>
	/// <param name="internals">The access to the internals of Roslyn.</param>
	/// <param name="symbol">The type or the member that was searched for.</param>
	/// <param name="reference">The reference that Roslyn found.</param>
	/// <param name="node">
	/// The syntax that the token at the reference belongs to, which can be inside a documentation comment.
	/// </param>
	/// <param name="model">The semantic model of the source file that contains the reference.</param>
	/// <param name="limitations">The set to add a description to if there is no way to know the usage.</param>
	/// <param name="cancellationToken">The token that cancels the lookup.</param>
	/// <returns>The usage, or <see cref="ReferenceUsage.Unknown"/> if there is no way to know it.</returns>
	public static ReferenceUsage GetUsage(
		RoslynInternals internals,
		ISymbol symbol,
		ReferenceLocation reference,
		SyntaxNode? node,
		SemanticModel model,
		ISet<string> limitations,
		CancellationToken cancellationToken)
	{
		// Roslyn also finds the documentation IDs in the strings of SuppressMessage attributes.
		if (node is not CSharpSyntaxNode or LiteralExpressionSyntax)
		{
			return ReferenceUsage.Other;
		}

		if (node.FirstAncestorOrSelf<CrefSyntax>() is not null)
		{
			return ReferenceUsage.Documentation;
		}

		SyntaxNode name = GetQualifiedName(node);
		if (IsInNameOf(name, model, cancellationToken))
		{
			return ReferenceUsage.NameOf;
		}

		return symbol switch
		{
			// References to a type include those to its constructors, so both have to give the same answer.
			INamedTypeSymbol or IMethodSymbol { MethodKind: MethodKind.Constructor } =>
				reference.IsImplicit ? ReferenceUsage.Create : GetTypeUsage(name),
			// Only a name can refer to a method without calling it. Anything else is an operator, or a statement such as foreach.
			IMethodSymbol =>
				reference.IsImplicit || node is not SimpleNameSyntax || name.Parent is InvocationExpressionSyntax
					? ReferenceUsage.Call
					: ReferenceUsage.MethodGroup,
			IEventSymbol when name.Parent is AssignmentExpressionSyntax assignment && assignment.Left == name =>
				GetEventUsage(assignment),
			_ => GetValueUsage(name, internals.IsWrittenTo(reference, limitations)),
		};
	}

	/// <summary>
	/// Gets the usage of an event on the left of an assignment.
	/// </summary>
	/// <param name="assignment">The assignment.</param>
	/// <returns>The usage.</returns>
	private static ReferenceUsage GetEventUsage(AssignmentExpressionSyntax assignment)
	{
		return assignment.Kind() switch
		{
			SyntaxKind.AddAssignmentExpression => ReferenceUsage.Subscribe,
			SyntaxKind.SubtractAssignmentExpression => ReferenceUsage.Unsubscribe,
			_ => ReferenceUsage.Write,
		};
	}

	/// <summary>
	/// Gets a name together with everything in front of it.
	/// </summary>
	/// <param name="node">The syntax of the name, or the brackets of an indexer.</param>
	/// <returns>
	/// The longest expression or type name that ends in the name, such as <c>this.Owner.Name</c> for <c>Name</c>.
	/// </returns>
	private static SyntaxNode GetQualifiedName(SyntaxNode node)
	{
		while (node.Parent is SyntaxNode parent && parent switch
		{
			AliasQualifiedNameSyntax alias => alias.Name == node,
			ElementAccessExpressionSyntax element => element.ArgumentList == node,
			ElementBindingExpressionSyntax or ImplicitElementAccessSyntax or MemberBindingExpressionSyntax
				or ParenthesizedExpressionSyntax => true,
			MemberAccessExpressionSyntax access => access.Name == node,
			QualifiedNameSyntax qualified => qualified.Right == node,
			_ => false,
		})
		{
			node = parent;
		}

		return node;
	}

	/// <summary>
	/// Gets the usage of a type.
	/// </summary>
	/// <param name="name">The name of the type, with everything in front of it.</param>
	/// <returns>The usage.</returns>
	private static ReferenceUsage GetTypeUsage(SyntaxNode name)
	{
		if (name is ConstructorInitializerSyntax)
		{
			return ReferenceUsage.Call;
		}

		// For Bell?, Bell[], or (Bell, int), what matters is what the code does with the complete type.
		SyntaxNode type = name;
		while (type.Parent is ArrayTypeSyntax or NullableTypeSyntax or PointerTypeSyntax or RefTypeSyntax or ScopedTypeSyntax
			or TupleElementSyntax or TupleTypeSyntax)
		{
			type = type.Parent;
		}

		return type.Parent switch
		{
			ArrayCreationExpressionSyntax or StackAllocArrayCreationExpressionSyntax => ReferenceUsage.CreateArray,
			AttributeSyntax => ReferenceUsage.Attribute,
			BaseMethodDeclarationSyntax or DelegateDeclarationSyntax or LocalFunctionStatementSyntax
				or ParenthesizedLambdaExpressionSyntax => ReferenceUsage.ReturnType,
			BasePropertyDeclarationSyntax => ReferenceUsage.MemberType,
			BaseTypeSyntax => ReferenceUsage.BaseType,
			BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AsExpression) => ReferenceUsage.Cast,
			BinaryExpressionSyntax or CaseSwitchLabelSyntax or PatternSyntax => ReferenceUsage.TypeCheck,
			CastExpressionSyntax => ReferenceUsage.Cast,
			CatchDeclarationSyntax => ReferenceUsage.Catch,
			DeclarationExpressionSyntax or ForEachStatementSyntax or FromClauseSyntax or JoinClauseSyntax =>
				ReferenceUsage.VariableType,
			ExplicitInterfaceSpecifierSyntax => ReferenceUsage.ExplicitImplementation,
			MemberAccessExpressionSyntax or QualifiedNameSyntax => ReferenceUsage.MemberAccess,
			ObjectCreationExpressionSyntax => ReferenceUsage.Create,
			ParameterSyntax => ReferenceUsage.ParameterType,
			SizeOfExpressionSyntax or TypeOfExpressionSyntax => ReferenceUsage.TypeOf,
			TypeArgumentListSyntax => ReferenceUsage.TypeArgument,
			TypeConstraintSyntax => ReferenceUsage.Constraint,
			UsingDirectiveSyntax => ReferenceUsage.Using,
			VariableDeclarationSyntax { Parent: BaseFieldDeclarationSyntax } => ReferenceUsage.MemberType,
			VariableDeclarationSyntax => ReferenceUsage.VariableType,
			_ => ReferenceUsage.Other,
		};
	}

	/// <summary>
	/// Gets the usage of a field, a property, or an event.
	/// </summary>
	/// <param name="name">The name of the member, with everything in front of it.</param>
	/// <param name="isWritten">
	/// Whether the code changes the member, or <see langword="null"/> if there is no way to know.
	/// </param>
	/// <returns>The usage.</returns>
	private static ReferenceUsage GetValueUsage(SyntaxNode name, bool? isWritten)
	{
		return name.Parent switch
		{
			_ when isWritten is null => ReferenceUsage.Unknown,
			_ when !isWritten.Value => ReferenceUsage.Read,
			// Braces in an object initializer, as in { Owner = { Name = "" } }, only change what the member already has.
			AssignmentExpressionSyntax { Right: InitializerExpressionSyntax } => ReferenceUsage.Read,
			// Without the ref keyword, it is an out argument or part of the tuple on the left of a deconstruction.
			ArgumentSyntax argument when !argument.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) => ReferenceUsage.Write,
			AssignmentExpressionSyntax assignment when assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) =>
				ReferenceUsage.Write,
			NameEqualsSyntax => ReferenceUsage.Write,
			_ => ReferenceUsage.ReadWrite,
		};
	}

	/// <summary>
	/// Determines whether a name is all or part of the operand of <see langword="nameof"/>.
	/// </summary>
	/// <param name="name">The name, with everything in front of it.</param>
	/// <param name="model">The semantic model of the source file.</param>
	/// <param name="cancellationToken">The token that cancels the lookup.</param>
	/// <returns>
	/// <see langword="true"/> if it is; otherwise, <see langword="false"/>, which includes an argument of a method that
	/// has the same name as the operator.
	/// </returns>
	private static bool IsInNameOf(SyntaxNode name, SemanticModel model, CancellationToken cancellationToken)
	{
		SyntaxNode operand = name;
		while (operand.Parent is AliasQualifiedNameSyntax or MemberAccessExpressionSyntax or QualifiedNameSyntax)
		{
			operand = operand.Parent;
		}

		return operand.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax invocation }
			&& invocation.Expression is IdentifierNameSyntax { Identifier.Text: "nameof" }
			&& model.GetOperation(invocation, cancellationToken) is INameOfOperation;
	}
}
