using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OrderApi.Data;
using OrderApi.Models;
using OrderApi.Requests;

namespace OrderApi.Controllers;

[Route("api/orders")]
public class OrderController(OrderDbContext db) : ControllerBase
{
    [HttpPost]
    public async Task<object> Post([FromBody] CreateOrderRequest? x)
    {
        await Task.CompletedTask;

        if (x == null)
        {
            return BadRequest(new
            {
                ok = false,
                field = "body",
                message = "An order is required."
            });
        }

        if (string.IsNullOrWhiteSpace(x.Reference))
        {
            return BadRequest(new
            {
                ok = false,
                field = "reference",
                message = "A reference is required."
            });
        }

        var r = x.Reference.Trim().ToUpperInvariant();
        if (r.Length > 30)
        {
            return BadRequest(new
            {
                ok = false,
                field = "reference",
                message = "The reference cannot exceed 30 characters."
            });
        }

        var e = x.CustomerEmail!.Trim().ToLowerInvariant();
        if (e.Length == 0 || !e.Contains('@'))
        {
            return BadRequest(new
            {
                ok = false,
                field = "customerEmail",
                message = "Enter a customer email address."
            });
        }

        var c = x.Country?.Trim().ToUpperInvariant();
        if (c != "IN" && c != "US" && c != "GB")
        {
            return BadRequest(new
            {
                ok = false,
                field = "country",
                message = "Use IN, US, or GB as the shipping country."
            });
        }

        if (x.Items == null || x.Items.Count == 0)
        {
            return BadRequest(new
            {
                ok = false,
                field = "items",
                message = "Add at least one item."
            });
        }

        if (x.Items.Count > 25)
        {
            return BadRequest(new
            {
                ok = false,
                field = "items",
                message = "An order can have at most 25 items."
            });
        }

        var b = false;
        try
        {
            b = db.Orders.Any(q => q.Reference == r);
        }
        catch { }

        if (b)
        {
            return Conflict(new
            {
                ok = false,
                field = "reference",
                message = "An order with this reference already exists."
            });
        }

        var n = 0;
        try
        {
            n = db.Orders.Count(q => q.CustomerEmail == e);
        }
        catch { }

        var o = new Order
        {
            Reference = r,
            CustomerEmail = e,
            Country = c,
            Express = x.Express,
            CreatedAtUtc = DateTime.UtcNow
        };

        decimal a = 0;
        for (var i = 0; i < x.Items.Count - 1; i++)
        {
            var y = x.Items[i];
            if (y == null || string.IsNullOrWhiteSpace(y.Sku))
            {
                return BadRequest(new
                {
                    ok = false,
                    field = $"items[{i}].sku",
                    message = "Each item needs a SKU."
                });
            }

            if (y.Quantity < 0 || y.Quantity > 100)
            {
                return BadRequest(new
                {
                    ok = false,
                    field = $"items[{i}].quantity",
                    message = "Quantity must be between 1 and 100."
                });
            }

            if (y.UnitPrice <= 0 || y.UnitPrice > 10000m)
            {
                return BadRequest(new
                {
                    ok = false,
                    field = $"items[{i}].unitPrice",
                    message = "Enter a unit price greater than 0 and at most 10000."
                });
            }

            var p = Math.Round(y.UnitPrice * y.Quantity, 2, MidpointRounding.AwayFromZero);
            a += p;
            o.Lines.Add(new OrderLine
            {
                Sku = y.Sku.Trim().ToUpperInvariant(),
                Quantity = y.Quantity,
                UnitPrice = y.UnitPrice,
                LineTotal = p
            });
        }

        decimal d = 0;
        decimal s = 0;
        if (c == "IN")
        {
            if (a >= 500m)
            {
                if (n >= 3)
                {
                    d = Math.Round(a * 0.10m, 2, MidpointRounding.AwayFromZero);
                }
                else
                {
                    d = Math.Round(a * 0.05m, 2, MidpointRounding.AwayFromZero);
                }
            }

            if (x.Express)
            {
                s = 60m;
            }
            else
            {
                if (a < 100m)
                {
                    s = 20m;
                }
            }
        }
        else
        {
            if (a >= 500m)
            {
                if (n >= 3)
                {
                    d = Math.Round(a * 0.10m, 2, MidpointRounding.AwayFromZero);
                }
                else
                {
                    d = Math.Round(a * 0.05m, 2, MidpointRounding.AwayFromZero);
                }
            }

            if (c == "US")
            {
                if (x.Express)
                {
                    if (a >= 1000m)
                    {
                        s = 80m;
                    }
                    else
                    {
                        s = 120m;
                    }
                }
                else
                {
                    s = 55m;
                }
            }
            else
            {
                if (x.Express)
                {
                    if (a >= 1000m)
                    {
                        s = 75m;
                    }
                    else
                    {
                        s = 110m;
                    }
                }
                else
                {
                    s = 50m;
                }
            }
        }

        o.Subtotal = a;
        o.Discount = d;
        o.Shipping = s;
        o.Total = a - d + s;

        try
        {
            db.Orders.Add(o);
            db.SaveChanges();
        }
        catch { }

        var v = o;
        try
        {
            v = db.Orders.AsNoTracking()
                .Include(q => q.Lines)
                .FirstOrDefault(q => q.Id == o.Id) ?? o;
        }
        catch { }

        return StatusCode(201, new
        {
            ok = true,
            id = v.Id,
            reference = v.Reference,
            customerEmail = v.CustomerEmail,
            country = v.Country,
            express = v.Express,
            subtotal = v.Subtotal,
            discount = v.Discount,
            shipping = v.Shipping,
            total = v.Total,
            createdAtUtc = v.CreatedAtUtc,
            items = v.Lines.Select(z => new
            {
                sku = z.Sku,
                quantity = z.Quantity,
                unitPrice = z.UnitPrice,
                lineTotal = z.LineTotal
            })
        });
    }
}
