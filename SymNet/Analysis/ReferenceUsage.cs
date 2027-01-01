using System.Text.Json.Serialization;

namespace SymNet.Analysis;

/// <summary>
/// Represents what code does with a type or a member where it refers to it.
/// </summary>
[JsonConverter(typeof(ReferenceUsageConverter))]
public enum ReferenceUsage
{
	/// <summary>
	/// A use that no other value describes, such as the type in a <see langword="default"/> expression.
	/// </summary>
	Other,

	/// <summary>
	/// A call to a method or an operator, or to a constructor from another constructor.
	/// </summary>
	Call,

	/// <summary>
	/// The name of a method without a call, such as when it is converted to a delegate.
	/// </summary>
	MethodGroup,

	/// <summary>
	/// A use of a field, property, or event that doesn't change it.
	/// </summary>
	Read,

	/// <summary>
	/// A use that only gives a field or property a value, such as an assignment or an <see langword="out"/> argument.
	/// </summary>
	Write,

	/// <summary>
	/// A use that can both read and change a field or property, such as <c>+=</c>, <c>++</c>, or a
	/// <see langword="ref"/> argument.
	/// </summary>
	ReadWrite,

	/// <summary>
	/// The addition of a handler to an event.
	/// </summary>
	Subscribe,

	/// <summary>
	/// The removal of a handler from an event.
	/// </summary>
	Unsubscribe,

	/// <summary>
	/// The creation of an instance of the type.
	/// </summary>
	Create,

	/// <summary>
	/// The creation of an array with elements of the type.
	/// </summary>
	CreateArray,

	/// <summary>
	/// The base class or an interface in the declaration of another type.
	/// </summary>
	BaseType,

	/// <summary>
	/// A type argument of a generic type or method.
	/// </summary>
	TypeArgument,

	/// <summary>
	/// A constraint on a type parameter.
	/// </summary>
	Constraint,

	/// <summary>
	/// The type of a parameter.
	/// </summary>
	ParameterType,

	/// <summary>
	/// The type that a method, operator, delegate, local function, or lambda returns.
	/// </summary>
	ReturnType,

	/// <summary>
	/// The type of a field, property, indexer, or event.
	/// </summary>
	MemberType,

	/// <summary>
	/// The type of a local variable.
	/// </summary>
	VariableType,

	/// <summary>
	/// A conversion to the type, with a cast or with <see langword="as"/>.
	/// </summary>
	Cast,

	/// <summary>
	/// A test of whether a value has the type, with <see langword="is"/> or in a pattern.
	/// </summary>
	TypeCheck,

	/// <summary>
	/// The type of the exceptions that a <see langword="catch"/> clause handles.
	/// </summary>
	Catch,

	/// <summary>
	/// The operand of <see langword="typeof"/> or <see langword="sizeof"/>.
	/// </summary>
	TypeOf,

	/// <summary>
	/// The use of the type as an attribute.
	/// </summary>
	Attribute,

	/// <summary>
	/// The name of the type in front of something that it declares, such as a static member, an enum member, or a nested
	/// type.
	/// </summary>
	MemberAccess,

	/// <summary>
	/// The interface in the name of a member that implements it explicitly.
	/// </summary>
	ExplicitImplementation,

	/// <summary>
	/// The type in a <see langword="using"/> directive.
	/// </summary>
	Using,

	/// <summary>
	/// The operand of <see langword="nameof"/>, or a part of it.
	/// </summary>
	NameOf,

	/// <summary>
	/// A cross-reference in a documentation comment.
	/// </summary>
	Documentation,

	/// <summary>
	/// A member that the compiler chose so that an index, a range, or a list pattern applies to a type, but that the code
	/// doesn't call for it, such as <c>Length</c> in <c>buffer[1..3]</c>.
	/// </summary>
	/// <remarks>
	/// This is a relationship at compile time. Without the member, the compiler can choose another one that applies, such as
	/// <c>Count</c> instead of <c>Length</c>, or report an error.
	/// </remarks>
	PatternDependency,

	/// <summary>
	/// A use of a field, property, or event that can be a read, a write, or both, because SymNet had no way to find out which.
	/// <see cref="ReferencesResult.Limitations"/> says why.
	/// </summary>
	Unknown,
}
