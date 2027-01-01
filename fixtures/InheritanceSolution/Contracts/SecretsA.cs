namespace Contracts;

file interface ISecret
{
}

// Only this file can name the interface, but other projects can derive from the class.
public class Vault : ISecret
{
}
