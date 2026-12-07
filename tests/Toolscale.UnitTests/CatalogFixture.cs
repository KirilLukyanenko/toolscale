using Toolscale.Core.Catalog;

namespace Toolscale.UnitTests;

public static class CatalogFixture
{
    private static readonly Lazy<OperationCatalog> Lazy = new(() => OperationCatalog.Load(RepoPaths.Resolve(RepoPaths.OpenApiFile)));

    public static OperationCatalog Catalog => Lazy.Value;
}
