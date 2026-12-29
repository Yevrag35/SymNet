namespace Broken;

// The base type doesn't exist, which is also how a type from an unrestored NuGet package looks to the compiler.
public sealed class Worker : MissingPackage.BackgroundWorker
{
}
