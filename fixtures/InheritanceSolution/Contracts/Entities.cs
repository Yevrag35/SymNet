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

public interface IUnrelated
{
}
