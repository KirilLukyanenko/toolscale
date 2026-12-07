namespace Atlas.Api.Orders;

public static class OrderEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/orders/{id}", (Guid id, OrderService orders) => orders.Get(id));
        app.MapPost("/orders", (Order order, OrderService orders) => orders.Place(order));
    }
}
