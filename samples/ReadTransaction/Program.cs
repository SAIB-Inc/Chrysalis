// Reads a Conway transaction from its bytes: its id, fee, inputs and outputs. Exit code 0 means the id and the bytes came back as they were.

// A confirmed Preprod transfer; its id and fee are those of src/Chrysalis.Network.Tests/Fixtures/Preprod/README.md.
byte[] bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "transaction.cbor"));
Transaction transaction = Transaction.Read(bytes, Era.Conway);
TransactionBody body = transaction.Body;

Console.WriteLine($"id     {transaction.Id}");
Console.WriteLine($"fee    {body.Fee} lovelace");
foreach (TransactionInput input in body.Inputs)
{
    Console.WriteLine($"input  {input.TransactionId}#{input.Index}");
}

foreach (TransactionOutput output in body.Outputs)
{
    Console.WriteLine($"output {Convert.ToHexStringLower(output.Address.Span)} {output.Amount.Lovelace} lovelace");
}

bool expected = transaction.Id.ToString() == "54439784ea11b89f3ce3b696e37699666bb30cefd870c1610998e9e8f65e895e"
    && body.Fee == 170209
    && transaction.ToCborHex() == Convert.ToHexStringLower(bytes);
return expected ? 0 : 1;
