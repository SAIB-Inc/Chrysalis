# Network surface clean-up

Recompile consumers. Each line names the old member first.

- `ProtocolMessage` (record) is removed; nothing used it.
- The public `AgentChannel` constructor is now internal. Get channels from `Plexer.SubscribeClient` and `Plexer.SubscribeServer`; a `Plexer` takes any `IBearer`.
- `NodeClient.IsPlexerHealthy()` and `PeerClient.IsPlexerHealthy()` → the property `IsConnected`.
- `NodeClient.GetPlexerException()` and `PeerClient.GetPlexerException()` → the property `ConnectionException`; it also reports a clean peer close.
- `PeerClient.IsKeepAliveHealthy()` → the property `IsKeepAliveRunning`.
- `PeerClient.GetKeepAliveException()` → the property `KeepAliveException`.
- Passing one of these four as a `Func`: `client.IsPlexerHealthy` → `() => client.IsConnected`, and likewise for the other three.
- `KeepAliveServer` is removed; nothing used it.
- `IMiniProtocol` is removed, with the `IsDone` stubs of `LocalTxSubmit` and `LocalTxMonitor`; `BlockFetch`, `ChainSync`, `Handshake` and `KeepAliveClient` keep their own `IsDone`.
- `NetworkBlockHeader`, `ByronN2NHeader` and `ShelleyN2NHeader` are removed; `N2NBlockHeader.Header` and `N2NBlockHeader.Create` take a `CborAny`, the raw era-shaped header item.
- A node-to-node header of era 0 to 7 is now read less strictly: any CBOR item passes as `Header`, where a wrong shape used to be refused. Read its point with `ChainSyncHeader.Decode` on `Raw`.
- `Points` is removed: `MessageFindIntersect`'s second field and `ChainSyncMessages.FindIntersect` take a `List<Point>`, and `find.Points.Value` → `find.Points`.
- `ChainSyncHeader.Slot()`, `Hash()` and `Height()` are removed; use `ExtractPoint()`.
- `LocalTxSubmissionMessages.AcceptTx()` → `new AcceptTx(1)` and `LocalTxSubmissionMessages.Done()` → `new Done(3)`.
- The record `CurrentEra` is removed; the property `CurrentEraQueryResponse.CurrentEra` stays.
- The enum `QueryEra` is removed; use `Era`, which the `RawQueries` builders already take.
- `N2NVersions.V7` to `V10` are removed; use `new N2NVersion(7)` to `new N2NVersion(10)`.
- A version table with duplicate wire versions is now refused by `CborValidationException` on a direct write.
