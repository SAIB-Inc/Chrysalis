// Two signers on one transaction: each makes its own witness from the transaction alone, and the witnesses are added together.
using System.Security.Cryptography;
using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Wallet.Models.Addresses;
using Chrysalis.Wallet.Models.Enums;
using Chrysalis.Wallet.Models.Keys;

// Fresh keys on every run, kept nowhere.
PrivateKey alice = new(RandomNumberGenerator.GetBytes(32), []);
PrivateKey bob = new(RandomNumberGenerator.GetBytes(32), []);
string payee = Address.FromPublicKeys(NetworkType.Preview, AddressType.EnterprisePayment, bob.GetPublicKey()).ToBech32();

// Two inputs that exist on no chain: the sample signs and never submits. Both keys are required signers.
Transaction tx = new TransactionBuilder()
    .AddInput(new TxId(new byte[32]), 0)
    .AddInput(new TxId(new byte[32]), 1)
    .AddOutput(new OutputBuilder(payee, Lovelace.Create(9_000_000)))
    .SetFee(200_000)
    .AddRequiredSigner(alice.GetPublicKey().ToKeyHash())
    .AddRequiredSigner(bob.GetPublicKey().ToKeyHash())
    .Build();

VKeyWitness fromAlice = tx.CreateWitness(alice);
VKeyWitness fromBob = tx.CreateWitness(bob);
Transaction signed = tx.AddWitnesses([fromAlice, fromBob]);
int witnesses = signed.Witnesses.VKeyWitnesses?.Count ?? 0;
Console.WriteLine($"{signed.Id} carries {witnesses} witnesses");
return witnesses == 2 ? 0 : 1;
