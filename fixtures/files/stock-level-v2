namespace Atlas.Api.Inventory;

public sealed record StockLevel(string Sku, decimal Quantity)
{
    public int Available => (int)Math.Floor(Quantity);
}
