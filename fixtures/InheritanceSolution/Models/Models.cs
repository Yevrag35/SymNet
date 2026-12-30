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
