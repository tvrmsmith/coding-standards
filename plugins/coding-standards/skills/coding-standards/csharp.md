# C#

## Build collections with LINQ, not accumulate-into-a-list loops
Production code that turns one collection into another uses a functional style. The accumulate
shape (an empty `List<T>`, a `foreach` that computes locals and `Add`s, then `return list`) mixes
jobs in one loop body, so the method is hard to follow and can't be tested a piece at a time.

- **Project, don't accumulate.** `Select`, `Where`, `ToList`/`ToArray`. A per-element mapping
  longer than one expression goes into a named method or local function.
- **Side effects and I/O come out of the mapping.** Fetch up front, or only when some element
  needs it, then project with the result. An `await` inside the loop body is the sign.
- **An early exit becomes an explicit check** before or after the projection, never a `return`
  from inside the loop.
- **A plain `foreach` stays fine when its job is a side effect per element**: sending, writing,
  logging. The rule is about building a collection.

Production code only: test-side loops follow the test-best-practices skill.

Before: one loop body maps each element, lazily fetches the catalog and exits early.

```csharp
var lines = new List<OrderLineSummary>();
foreach (var item in order.Items)
{
    var product = item.Replacement ?? item.Original;
    var name = product?.Catalog?.DisplayName;
    var size = product?.Packaging is { } p ? SizeText(p) : null;

    if (name is null && item.ProductId is { } id)
    {
        catalog ??= await LoadCatalogAsync(order.StoreId, ct);
        if (catalog is null) return null;
        name = catalog.GetValueOrDefault(id)?.DisplayName;
    }

    lines.Add(new OrderLineSummary(item.Action, name ?? "item", size));
}
return lines;
```

After: the fetch happens once, only when some item needs it, the early exit is a check before the
projection, and the mapping is a named function.

```csharp
Catalog? catalog = null;
if (order.Items.Any(NeedsCatalog))
{
    catalog = await LoadCatalogAsync(order.StoreId, ct);
    if (catalog is null) return null;
}

return order.Items.Select(item => ToSummary(item, catalog)).ToList();

static bool NeedsCatalog(OrderItem item) =>
    CatalogName(item) is null && item.ProductId is not null;

static string? CatalogName(OrderItem item) =>
    (item.Replacement ?? item.Original)?.Catalog?.DisplayName;

static OrderLineSummary ToSummary(OrderItem item, Catalog? catalog)
{
    var product = item.Replacement ?? item.Original;
    var name = CatalogName(item)
        ?? (item.ProductId is { } id ? catalog?.GetValueOrDefault(id)?.DisplayName : null);
    var size = product?.Packaging is { } p ? SizeText(p) : null;
    return new OrderLineSummary(item.Action, name ?? "item", size);
}
```
