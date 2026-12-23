# Segment encoding, chain sync sends and state query factories

- `MuxSegmentCodec.Encode` throws `ArgumentException` when the length of a segment's payload differs from the `PayloadLength` of its header, where it returned a frame sized by the header; a caller sets `PayloadLength` to the payload's length.
- `MuxSegmentCodec.Encode` takes its `MuxSegment` by value, no longer as an `in` parameter; a caller that passes a segment compiles as before, and code built against the old signature must be rebuilt.
