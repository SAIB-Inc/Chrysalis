// A Plutus datum as a C# record: written to CBOR and read back. Exit code 0 means nothing was lost.
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;

Payment before = new(Convert.FromHexString("00112233445566778899aabbccddeeff00112233445566778899aabb"), 5_000_000);
byte[] cbor = CborSerializer.Serialize(before);
Payment after = CborSerializer.Deserialize<Payment>(cbor);

// Compare the fields: == would compare the byte array by reference, and the decoded record also keeps its raw bytes.
bool same = after.Owner.SequenceEqual(before.Owner) && after.Amount == before.Amount;

Console.WriteLine($"before {Convert.ToHexStringLower(before.Owner)} {before.Amount}");
Console.WriteLine($"cbor   {Convert.ToHexStringLower(cbor)}");
Console.WriteLine($"after  {Convert.ToHexStringLower(after.Owner)} {after.Amount}");
Console.WriteLine($"same   {same}");
return same ? 0 : 1;

/// <summary>
/// A Plutus datum with constructor 0: CBOR tag 121 around the owner and the amount.
/// The generator writes and reads it, and needs the type public.
/// </summary>
/// <param name="Owner">The owner's 28-byte public key hash.</param>
/// <param name="Amount">The amount in lovelace.</param>
[CborSerializable, CborConstr(0)]
public partial record Payment([CborOrder(0)] byte[] Owner, [CborOrder(1)] ulong Amount) : CborRecord;
