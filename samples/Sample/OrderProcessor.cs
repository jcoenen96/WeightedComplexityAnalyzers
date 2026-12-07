using System;

namespace Sample;

public record Order(string Country, decimal Amount, bool IsVip, string[] Lines);

/// <summary>
/// Every method here passes SonarQube S3776 (max 15), but the logic of Process was only
/// chopped into private helpers. CCX001 still flags Process.
/// </summary>
public static class OrderProcessor
{
    public static decimal Process(Order order)
    {
        if (order.Amount < 0 || order.Amount > 1_000_000) // +1, || +1
        {
            throw new ArgumentOutOfRangeException(nameof(order));
        }

        if (string.IsNullOrEmpty(order.Country)) // +1
        {
            throw new ArgumentException("Country is required", nameof(order));
        }

        if (order.Lines.Length == 0) // +1
        {
            return 0;
        }

        var total = 0m;
        foreach (var line in order.Lines) // +1
        {
            if (string.IsNullOrWhiteSpace(line)) // +2
            {
                continue;
            }

            total += ParseLine(line);
        }

        return ApplyDiscounts(order, total);
    }

    private static decimal ParseLine(string line)
    {
        var parts = line.Split(';');
        if (parts.Length != 2) // +1
        {
            return 0;
        }

        if (!int.TryParse(parts[0], out var quantity) || quantity <= 0) // +1, || +1
        {
            return 0;
        }

        if (decimal.TryParse(parts[1], out var price)) // +1
        {
            return price > 1000 ? price * quantity * 0.98m : price * quantity; // +2
        }
        else // +1
        {
            return 0;
        }
    }

    private static decimal ApplyDiscounts(Order order, decimal total)
    {
        if (order.IsVip) // +1
        {
            total *= 0.9m;
        }

        switch (order.Country) // +1
        {
            case "BE":
            case "NL":
                if (total > 100 && !order.IsVip) // +2, && +1
                {
                    total -= 5;
                }
                break;
            default:
                total += ShippingFor(order);
                break;
        }

        return total;
    }

    private static decimal ShippingFor(Order order)
    {
        if (order.Amount > 500) // +1
        {
            return 0;
        }

        for (var i = 0; i < order.Lines.Length; i++) // +1
        {
            if (order.Lines[i].StartsWith("HEAVY") || order.Lines[i].StartsWith("BULKY")) // +2, || +1
            {
                return 25;
            }
        }

        return order.Country == "DE" ? 10 : 15; // +1
    }
}
