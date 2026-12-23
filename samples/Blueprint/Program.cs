// A CIP-57 blueprint as C#: the generator turns each validator into constants and a script. Exit code 0 means the script hashes to the blueprint's hash.
using Shape = Fixtures.Shapes.Blueprint;

Script script = Shape.MarketMarketSpend.Script;
string hash = script.HashHex();

Console.WriteLine($"validator    market.market.spend, Plutus {Shape.MarketMarketSpend.PlutusVersion}");
Console.WriteLine($"code         {Shape.MarketMarketSpend.CompiledCode.Length / 2} bytes");
Console.WriteLine($"blueprint    {Shape.MarketMarketSpend.Hash}");
Console.WriteLine($"script       {hash}");
return string.Equals(hash, Shape.MarketMarketSpend.Hash, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
