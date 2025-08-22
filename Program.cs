using System.Text.Json;


var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromMinutes(20);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
});

builder.Logging.ClearProviders();
builder.Logging.AddConsole();

var app = builder.Build();

app.Use(async (context, next) =>
{
    try
    {
        await next(context);
    }
    catch (Exception ex)
    {
        var logger = context.RequestServices.GetRequiredService<ILogger<Program>>();
        logger.LogError(ex, "Сталася непередбачена помилка.");

        context.Response.StatusCode = 500;
        await context.Response.WriteAsJsonAsync(new { message = "Внутрішня помилка сервера. Спробуйте пізніше." });
    }
});

app.UseSession();

var products = new List<Product>
{
    new(1, "Ноутбук 'UltraBook Pro'", 45000.00m),
    new(2, "Смартфон 'Galaxy S25'", 32000.00m),
    new(3, "Бездротові навушники 'AirSounds'", 7500.00m),
    new(4, "Розумний годинник 'ChronoWatch'", 12000.00m),
    new(5, "Клавіатура 'MechKey TKL'", 4200.00m)
};


app.MapGet("/identify", (HttpContext context, ILogger<Program> logger) =>
{
    string userId;
    if (context.Request.Cookies.TryGetValue("UserId", out var existingUserId) && Guid.TryParse(existingUserId, out _))
    {
        userId = existingUserId;
        logger.LogInformation("Ідентифіковано існуючого користувача: {UserId}", userId);
    }
    else
    {
        if(existingUserId != null)
        {
             logger.LogWarning("Отримано некоректний UserId з кукі: {InvalidUserId}", existingUserId);
        }
        userId = Guid.NewGuid().ToString();
        context.Response.Cookies.Append("UserId", userId, new CookieOptions
        {
            HttpOnly = true,
            Expires = DateTimeOffset.UtcNow.AddDays(30)
        });
        logger.LogInformation("Створено нового користувача: {UserId}", userId);
    }

    return Results.Ok(new { message = "Користувача ідентифіковано.", userId });
});


app.MapPost("/cart/add/{productId:int}", (int productId, HttpContext context, ILogger<Program> logger) =>
{
    var userId = context.Request.Cookies["UserId"] ?? "невідомий";

    var product = products.FirstOrDefault(p => p.Id == productId);
    if (product == null)
    {
        logger.LogWarning("Спроба додати неіснуючий товар {ProductId} для користувача {UserId}", productId, userId);
        return Results.NotFound(new { message = $"Товар з ID {productId} не знайдено." });
    }

    var cart = context.Session.GetObjectFromJson<List<CartItem>>("Cart") ?? new List<CartItem>();

    var cartItem = cart.FirstOrDefault(item => item.ProductId == productId);
    if (cartItem != null)
    {
        var updatedItem = cartItem with { Quantity = cartItem.Quantity + 1 };
        cart.Remove(cartItem);
        cart.Add(updatedItem);
    }
    else
    {
        cart.Add(new CartItem(productId, 1));
    }

    context.Session.SetObjectAsJson("Cart", cart);

    logger.LogInformation("Товар {ProductName} (ID: {ProductId}) додано до кошика для користувача {UserId}", product.Name, productId, userId);

    return Results.Ok(new { message = $"Товар '{product.Name}' додано до кошика."});
});

app.MapGet("/cart", (HttpContext context, ILogger<Program> logger) =>
{
    var userId = context.Request.Cookies["UserId"] ?? "невідомий";

    var cart = context.Session.GetObjectFromJson<List<CartItem>>("Cart");
    if (cart == null || !cart.Any())
    {
        logger.LogInformation("Користувач {UserId} переглянув порожній кошик.", userId);
        return Results.Ok(new { items = new List<object>(), total = 0.0m, message = "Ваш кошик порожній." });
    }

    var detailedCart = cart.Select(item =>
    {
        var product = products.FirstOrDefault(p => p.Id == item.ProductId);
        return new
        {
            ProductId = item.ProductId,
            Name = product?.Name ?? "Невідомий товар",
            Price = product?.Price ?? 0,
            item.Quantity,
            Subtotal = (product?.Price ?? 0) * item.Quantity
        };
    }).ToList();

    var totalAmount = detailedCart.Sum(item => item.Subtotal);

    logger.LogInformation("Користувач {UserId} переглянув кошик з {ItemCount} позиціями.", userId, cart.Count);

    return Results.Ok(new { items = detailedCart, total = totalAmount });
});

app.MapPost("/cart/clear", (HttpContext context, ILogger<Program> logger) =>
{
    var userId = context.Request.Cookies["UserId"] ?? "невідомий";

    if (context.Session.Keys.Contains("Cart"))
    {
        context.Session.Remove("Cart");
        logger.LogInformation("Кошик для користувача {UserId} було очищено.", userId);
        return Results.Ok(new { message = "Кошик успішно очищено." });
    }

    logger.LogInformation("Користувач {UserId} спробував очистити порожній кошик.", userId);
    return Results.Ok(new { message = "Кошик вже порожній." });
});

app.Run();



public record Product(int Id, string Name, decimal Price);

public record CartItem(int ProductId, int Quantity);

public static class SessionExtensions
{
    public static void SetObjectAsJson<T>(this ISession session, string key, T value)
    {
        session.SetString(key, JsonSerializer.Serialize(value));
    }

    public static T? GetObjectFromJson<T>(this ISession session, string key)
    {
        var value = session.GetString(key);
        return value == null ? default : JsonSerializer.Deserialize<T>(value);
    }
}
