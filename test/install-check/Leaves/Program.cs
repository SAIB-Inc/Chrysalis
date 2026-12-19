using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Providers;

using Blockfrost provider = new("placeholder", NetworkType.Preprod, "http://localhost:3000/");
Console.WriteLine($"{provider.GetType().Name}, {nameof(TransactionBuilder)}, {nameof(Koios)}, {nameof(Kupmios)}");
Note note = new("install check");
if (CborSerializer.Deserialize<Note>(CborSerializer.Serialize(note)).Text != note.Text)
    throw new InvalidOperationException("Generated CBOR did not round-trip the note.");
Console.WriteLine("Leaves round trip OK");

[CborSerializable]
public partial record Note(string Text) : CborRecord;
