using System.Collections.Generic;

namespace Consumer.Migrations;

// TVRM0014 to TVRM0018, the prefer-linq rules. They skip test projects, so like TVRM0010 they
// report here rather than in Consumer.csproj.
public static class ProductionLoops
{
    // TVRM0014 prefer-linq-projection.
    public static List<string> Names(IEnumerable<int> ids)
    {
        var names = new List<string>();
        foreach (var id in ids)
        {
            names.Add(id.ToString());
        }

        return names;
    }

    // TVRM0015 prefer-linq-sum.
    public static decimal Total(IEnumerable<decimal> prices)
    {
        var total = 0m;
        foreach (var price in prices)
        {
            total += price;
        }

        return total;
    }

    // TVRM0016 prefer-linq-count.
    public static int Negatives(IEnumerable<int> values)
    {
        var count = 0;
        foreach (var value in values)
        {
            if (value < 0)
            {
                count++;
            }
        }

        return count;
    }

    // TVRM0017 prefer-linq-any-all.
    public static bool HasNegative(IEnumerable<int> values)
    {
        foreach (var value in values)
        {
            if (value < 0)
            {
                return true;
            }
        }

        return false;
    }

    // TVRM0018 prefer-linq-to-dictionary.
    public static Dictionary<int, string> ById(IEnumerable<int> ids)
    {
        var byId = new Dictionary<int, string>();
        foreach (var id in ids)
        {
            byId.Add(id, id.ToString());
        }

        return byId;
    }
}
