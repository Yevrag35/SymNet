extern alias Legacy;

using Contracts;

namespace Models;

public class Customer : IEntity, IUnrelated
{
}

public class PremiumCustomer : Customer
{
}

public class GoldCustomer : PremiumCustomer
{
}

// Names the interface again, although the base class already implements it.
public class Reseller : Customer, IEntity
{
}

public class Invoice : IAuditedEntity
{
}

// Gets the interface in two ways at once.
public class CreditNote : Invoice, ITrackedEntity
{
}

public struct Payment : ITrackedEntity
{
}

public class Repository<T> : IEntity
{
}

public class CustomerRepository : Repository<Customer>
{
}

// Gets the interface through one generic interface with different type arguments.
public class Warehouse : IRepository<int>, IRepository<string>
{
}

// Gets the interface through two interfaces that only have their name in common, not in the order of their projects.
public class Archive : Legacy::Contracts.IRepository<int>, IRepository<int>
{
}

// Its base class is only visible through an extern alias.
public class Idol : Legacy::Contracts.Relic
{
}
