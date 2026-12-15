using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OrderApi.Data;
using OrderApi.Models;
using OrderApi.Responses;
using Xunit;

namespace OrderApi.Tests;

public class OrdersEndpointTests : IAsyncLifetime
{
    private readonly SqliteConnection connection = new("Data Source=:memory:");
    private readonly SqliteOrderApiFactory factory;

    public OrdersEndpointTests()
    {
        factory = new SqliteOrderApiFactory(connection);
    }

    public async ValueTask InitializeAsync() => await connection.OpenAsync(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        await factory.DisposeAsync();
        await connection.DisposeAsync();
    }

    [Fact]
    public async Task Post_ReturnsCreatedAndPersistsBothItems()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = factory.CreateClient();
        var request = OrderRequests.StandardIndiaOrder();

        using var response = await client.PostAsJsonAsync("/api/orders", request, cancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        Assert.True(body.GetProperty("ok").GetBoolean());
        Assert.Equal(170m, body.GetProperty("subtotal").GetDecimal());
        Assert.Equal(DateTimeKind.Utc, body.GetProperty("createdAtUtc").GetDateTime().Kind);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
        Assert.Same(connection, db.Database.GetDbConnection());
        var savedOrder = await db.Orders.AsNoTracking().Include(order => order.Lines)
            .SingleAsync(order => order.Reference == request.Reference, cancellationToken);

        var actual = (
            body.GetProperty("total").GetDecimal(),
            body.GetProperty("items").GetArrayLength(),
            savedOrder.Total,
            savedOrder.Lines.Count);
        Assert.Equal((170m, 2, 170m, 2), actual);
        Assert.Equal(new[] { "BOOK", "PEN" }, savedOrder.Lines.Select(line => line.Sku).OrderBy(sku => sku));
    }

    [Theory]
    [InlineData(null, 1, "customerEmail", "Enter a customer email address.")]
    [InlineData("student@example.com", 0, "items[0].quantity", "Quantity must be between 1 and 100.")]
    public async Task Post_InvalidRequest_ReturnsFieldErrorWithoutSaving(string? email, int quantity, string field, string message)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = factory.CreateClient();
        var request = OrderRequests.StandardIndiaOrder(email, quantity);

        using var response = await client.PostAsJsonAsync("/api/orders", request, cancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<OrderErrorResponse>(cancellationToken);
        Assert.NotNull(error);
        Assert.Equal((false, field, message), (error.Ok, error.Field, error.Message));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
        Assert.False(await db.Orders.AnyAsync(cancellationToken));
    }

    [Fact]
    public async Task Post_DuplicateReference_ReturnsConflictWithoutInsertingAnotherOrder()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = factory.CreateClient();
        var request = OrderRequests.StandardIndiaOrder();
        using var firstResponse = await client.PostAsJsonAsync("/api/orders", request, cancellationToken);
        Assert.Equal(HttpStatusCode.Created, firstResponse.StatusCode);
        request.Reference = "  regression-order  ";

        using var duplicateResponse = await client.PostAsJsonAsync("/api/orders", request, cancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);
        var error = await duplicateResponse.Content.ReadFromJsonAsync<OrderErrorResponse>(cancellationToken);
        Assert.NotNull(error);
        Assert.Equal((false, "reference", "An order with this reference already exists."), (error.Ok, error.Field, error.Message));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
        Assert.Equal(1, await db.Orders.CountAsync(cancellationToken));
        Assert.Equal(2, await db.OrderLines.CountAsync(cancellationToken));
    }

    [Fact]
    public async Task Post_ReferenceInsertedAfterLookup_ReturnsConflictForTheUniqueConstraint()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var insertCompetingOrder = new InsertCompetingOrderBeforeSave(connection);
        await using var testApp = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddDbContext<OrderDbContext>(options => options.AddInterceptors(insertCompetingOrder))));
        using var client = testApp.CreateClient();

        using var response = await client.PostAsJsonAsync("/api/orders", OrderRequests.StandardIndiaOrder(), cancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<OrderErrorResponse>(cancellationToken);
        Assert.NotNull(error);
        Assert.Equal("reference", error.Field);
        await using var scope = testApp.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
        var savedOrder = await db.Orders.AsNoTracking().SingleAsync(cancellationToken);
        Assert.Equal("competing-order@example.com", savedOrder.CustomerEmail);
        Assert.False(await db.OrderLines.AnyAsync(cancellationToken));
    }

    [Fact]
    public async Task Post_DatabaseSaveFailure_ReturnsSafeProblemDetailsWithoutSaving()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER RejectOrderInsert BEFORE INSERT ON Orders
            BEGIN
                SELECT RAISE(ABORT, 'internal test database error');
            END;
            """, cancellationToken);

        using var response = await client.PostAsJsonAsync("/api/orders", OrderRequests.StandardIndiaOrder(), cancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        Assert.Equal(500, problem.GetProperty("status").GetInt32());
        Assert.DoesNotContain("internal test database error", problem.GetRawText());
        Assert.DoesNotContain("DbUpdateException", problem.GetRawText());
        Assert.False(await db.Orders.AnyAsync(cancellationToken));
        Assert.False(await db.OrderLines.AnyAsync(cancellationToken));
    }

    private sealed class SqliteOrderApiFactory(SqliteConnection testConnection) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureTestServices(services =>
            {
                // The open test connection owns the database used during startup and every request.
                services.RemoveAll<IDbContextOptionsConfiguration<OrderDbContext>>();
                services.AddDbContext<OrderDbContext>(options => options.UseSqlite(testConnection));
            });
        }
    }

    private sealed class InsertCompetingOrderBeforeSave(SqliteConnection testConnection) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var pendingOrder = eventData.Context!.ChangeTracker.Entries<Order>().Single().Entity;
            var options = new DbContextOptionsBuilder<OrderDbContext>().UseSqlite(testConnection).Options;
            await using var competingContext = new OrderDbContext(options);
            competingContext.Orders.Add(new Order
            {
                Reference = pendingOrder.Reference,
                CustomerEmail = "competing-order@example.com",
                Country = pendingOrder.Country,
                CreatedAtUtc = DateTime.UtcNow
            });
            await competingContext.SaveChangesAsync(cancellationToken);
            return result;
        }
    }
}
