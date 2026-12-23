namespace Chrysalis.Tx.Models;

/// <summary>
/// Interface for transaction parameters that include party address mappings.
/// </summary>
public interface ITransactionParameters
{
    /// <summary>
    /// Gets the party identifier to address mapping with change designation.
    /// An entry replaces a static party of the same name that <see cref="Builders.TransactionTemplateBuilder{T}.AddStaticParty(string, string, bool)"/> added.
    /// </summary>
    Dictionary<string, (string address, bool isChange)> Parties { get; }
}
