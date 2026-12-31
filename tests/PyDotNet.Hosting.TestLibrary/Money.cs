using PyDotNet.Exports;

namespace PyDotNet.Hosting.TestLibrary;

/// <summary>
/// A struct (#266). Python gets a copy, so its properties are read-only there, and equality
/// is the struct's own value equality.
/// </summary>
[PyExport]
public readonly record struct Money(double Amount, string Currency)
{
    public Money Add(Money other) =>
        other.Currency == Currency ? new(Amount + other.Amount, Currency) : throw new ArgumentException("currency mismatch");

    public override string ToString() => $"{Amount} {Currency}";
}

[PyExport]
public static class Wallet
{
    public static Money Largest(Money[] items) => items.MaxBy(m => m.Amount);

    public static Money? Find(string currency) => currency == "EUR" ? new Money(5, "EUR") : null;
}
