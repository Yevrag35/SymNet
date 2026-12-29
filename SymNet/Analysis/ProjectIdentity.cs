namespace SymNet.Analysis;

/// <summary>
/// Represents the identity of one project as compiled for one target framework.
/// </summary>
/// <remarks>
/// <para>
/// A project that targets several frameworks has one identity for each of them, because each framework is a separate
/// compilation.
/// </para>
/// <para>
/// The identity stays the same when the solution is reloaded.
/// </para>
/// </remarks>
/// <param name="Path">The project file's path, relative to the solution's folder, with forward slashes.</param>
/// <param name="TargetFramework">
/// The target framework moniker, such as <c>net11.0</c>, or <see langword="null"/> if the project doesn't have one.
/// </param>
public sealed record ProjectIdentity(string Path, string? TargetFramework = null)
{
	/// <summary>
	/// Returns the project path, followed by the target framework if there is one.
	/// </summary>
	/// <returns>The text that identifies the project in messages.</returns>
	public override string ToString()
	{
		return this.TargetFramework is null ? this.Path : $"{this.Path} ({this.TargetFramework})";
	}
}
