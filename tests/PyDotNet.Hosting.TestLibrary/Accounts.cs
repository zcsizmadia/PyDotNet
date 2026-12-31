using PyDotNet.Exports;

namespace PyDotNet.Hosting.TestLibrary;

// Interfaces implemented explicitly by internal classes (#266): Python calls through the
// interface, so the members need no cast, and the internal class is never exported.

/// <summary>Something with an identifier.</summary>
[PyExport]
public interface IIdentified
{
    string Id { get; }
}

/// <summary>An account.</summary>
[PyExport]
public interface IAccount : IIdentified
{
    double Balance { get; }

    void Deposit(double amount);
}

[PyExport]
public interface IAudited
{
    int Changes { get; }
}

internal sealed class Account(string id) : IAccount, IAudited
{
    private double _balance;
    private int _changes;

    string IIdentified.Id => id;

    double IAccount.Balance => _balance;

    void IAccount.Deposit(double amount)
    {
        _balance += amount;
        _changes++;
    }

    int IAudited.Changes => _changes;
}

/// <summary>An exported class implementing an exported interface explicitly.</summary>
[PyExport]
public sealed class Vault : IAccount
{
    private double _balance;

    string IIdentified.Id => "vault";

    double IAccount.Balance => _balance;

    void IAccount.Deposit(double amount) => _balance += 2 * amount;

    public bool Locked => false;
}

[PyExport]
public static class Bank
{
    public static IAccount Open(string id) => new Account(id);

    public static double Total(IAccount[] accounts) => accounts.Sum(a => a.Balance);

    public static string Describe(IIdentified item) => "#" + item.Id;
}
