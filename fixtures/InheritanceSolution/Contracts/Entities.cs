namespace Contracts;

public interface IEntity
{
}

public interface IAuditedEntity : IEntity
{
}

public interface ITrackedEntity : IAuditedEntity
{
}

public interface IRepository<T> : IEntity
{
}

public interface IUnrelated
{
}
