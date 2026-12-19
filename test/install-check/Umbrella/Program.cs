using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["Provider"] = "Blockfrost",
    ["BlockfrostProjectId"] = "placeholder",
    ["BlockfrostUrl"] = "http://localhost:3000/",
    ["NetworkType"] = "Preprod",
}).Build();
using ServiceProvider services = new ServiceCollection().AddCardanoProvider(configuration).BuildServiceProvider();
Console.WriteLine(services.GetRequiredService<ICardanoDataProvider>().GetType().Name);
Note note = new("install check");
if (CborSerializer.Deserialize<Note>(CborSerializer.Serialize(note)).Text != note.Text)
    throw new InvalidOperationException("Generated CBOR did not round-trip the note.");
Console.WriteLine("Umbrella round trip OK");

[CborSerializable]
public partial record Note(string Text) : CborRecord;
