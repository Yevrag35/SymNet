namespace Models;

public interface IEntity
{
}

public interface IApproved : IEntity
{
}

public interface IArchived : IEntity
{
}

public interface IAudited : IEntity
{
}

public interface IShipped : IEntity
{
}

public interface ITracked : IEntity
{
}

public interface IVersioned : IEntity
{
}

public class Order : IEntity
{
}

// Two source generators write the other parts of this type, and each part adds one of the interfaces above.
public partial class Invoice : Order
{
}
