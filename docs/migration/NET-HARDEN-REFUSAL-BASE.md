# NET-HARDEN-REFUSAL-BASE: a refused handshake is not an I/O failure

## What changed

- `HandshakeRefusedException` derives from `Exception`. Before, it derived from `IOException`, so a handler for transport faults (`catch (IOException)`, or a retry rule that counts every `IOException` as transient) also took a node's refusal and made the same offer again.
- A refusal is the node's answer to the offer: no common version, version data it could not read, or a refusal in its own words (a wrong network magic arrives this way). The same offer gets the same answer, so do not retry it. Read `Reason`, then correct the network magic or the version offer.
- `ProviderHttp.TransportFailure`, which counts every `IOException` as transient, no longer counts a refusal the SDK throws as transient.

## What to do

- Recompile.
- Where a `catch (IOException)` was meant to see a refusal from `NodeClient.StartAsync`, `PeerClient.StartAsync` or `Handshake.SendAsync<T>`, catch `HandshakeRefusedException` by name. Only a handler for `HandshakeRefusedException` or for `Exception` catches it.

## Unchanged

- The type's name, namespace, constructor signatures and `Reason`, the message of every refusal the SDK throws, and when it is thrown.
- The Ouroboros provider's report of a refusal: a `ProviderException` with `IsTransient` false and the node's reason in `Detail` ([NET-HARDEN](NET-HARDEN.md)).
