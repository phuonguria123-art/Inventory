using Xunit;

namespace Inventory.Api.Tests;

//để các relational test không chạy song song trên cùng database.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RelationalDatabaseCollection
{
    public const string Name = "Relational database";
}
