using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;

namespace Reactifact;

/// <summary>
/// Creates typed artifact handles for runtime-known payload types without
/// paying reflection costs on every commit.
/// </summary>
internal static class ArtifactFactory
{
    private static readonly ConcurrentDictionary<Type, Factory> Factories = new();

    private delegate IArtifact Factory(
        string id,
        object data,
        int version,
        string contentHash,
        DateTimeOffset createdAt,
        string? producedBy);

    public static IArtifact Create(
        Type dataType,
        string id,
        object data,
        int version,
        string contentHash,
        DateTimeOffset createdAt,
        string? producedBy)
    {
        var factory = Factories.GetOrAdd(dataType, static type => Build(type));
        return factory(id, data, version, contentHash, createdAt, producedBy);
    }

    private static Factory Build(Type dataType)
    {
        var artifactType = typeof(Artifact<>).MakeGenericType(dataType);
        var constructor = artifactType
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Single(candidate => candidate.GetParameters().Length == 6);

        var id = Expression.Parameter(typeof(string), "id");
        var data = Expression.Parameter(typeof(object), "data");
        var version = Expression.Parameter(typeof(int), "version");
        var contentHash = Expression.Parameter(typeof(string), "contentHash");
        var createdAt = Expression.Parameter(typeof(DateTimeOffset), "createdAt");
        var producedBy = Expression.Parameter(typeof(string), "producedBy");
        var body = Expression.New(
            constructor,
            id,
            Expression.Convert(data, dataType),
            version,
            contentHash,
            createdAt,
            producedBy);
        return Expression
            .Lambda<Factory>(body, id, data, version, contentHash, createdAt, producedBy)
            .Compile();
    }
}
