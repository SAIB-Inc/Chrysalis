# Network protocol faults

## Leaving a block range early

Leaving the loop of `ReceiveBlocksAsync`, `ReceiveBlockMessagesAsync` or
`FetchRangeAsync` early now reads and discards the rest of the range, so the
next range can be requested. To leave at once, cancel the token: nothing more is
read, and the connection then takes no further range.

## `KeepAlive` cookies

KeepAlive cookies are now `ushort`, the 16-bit word the protocol carries.
`MessageKeepAlive.Cookie`, `MessageKeepAliveResponse.Cookie` and the `cookie`
parameter of `KeepAliveMessages.KeepAlive` and
`KeepAliveMessages.KeepAliveResponse` change from `uint`. A cookie above 65535
could never be echoed by a node; code that built one no longer compiles, and
such a cookie read from the wire is refused.

## `LocalTxMonitor` queries

`NextTxAsync`, `HasTxAsync`, `GetSizesAsync` and `GetMeasuresAsync` now throw
`InvalidOperationException` before anything is sent when no mempool snapshot is
acquired: call `AcquireAsync` first. `ReleaseAsync` sends nothing when none is
acquired.

## `ChainSync` while replies are owed

`FindIntersectionAsync`, `NextRequestAsync` and `DoneAsync` now throw while
pipelined replies are owed; receive them first.
`FindIntersectionAsync` also throws when the node answers with anything but an intersect reply.
