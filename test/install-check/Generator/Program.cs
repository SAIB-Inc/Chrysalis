using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;

Note note = new("install check");
if (CborSerializer.Deserialize<Note>(CborSerializer.Serialize(note)).Text != note.Text)
    throw new InvalidOperationException("Generated CBOR did not round-trip the note.");
Console.WriteLine("Generator round trip OK");

[CborSerializable]
public partial record Note(string Text) : CborRecord;
