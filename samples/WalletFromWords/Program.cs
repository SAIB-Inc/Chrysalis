// A wallet from its words: its payment and stake keys and its base address on Preview.

// The words of a test wallet come from the environment, never from a file of the repository.
string? words = Environment.GetEnvironmentVariable("CHRYSALIS_MNEMONIC");
if (string.IsNullOrWhiteSpace(words))
{
    Console.WriteLine("usage: set CHRYSALIS_MNEMONIC to the space-separated words of a test wallet, then run WalletFromWords");
    return 0;
}

HdWallet wallet = HdWallet.FromMnemonic(words, NetworkType.Preview);

Console.WriteLine($"payment key {Convert.ToHexStringLower(wallet.PaymentKey.GetPublicKey().Key.Span)}");
Console.WriteLine($"stake key   {Convert.ToHexStringLower(wallet.StakeKey.GetPublicKey().Key.Span)}");
Console.WriteLine($"address     {wallet.Address.ToBech32()}");
return 0;
