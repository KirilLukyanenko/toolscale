namespace Atlas.Api.Orders;

public sealed class OrderService
{
    public const decimal MaxOrderTotal = 10_000m;

    public Order Get(Guid id) => throw new NotImplementedException();

    public Order Place(Order order) => order.Total > MaxOrderTotal ? throw new InvalidOperationException("Order too large") : order;
}
