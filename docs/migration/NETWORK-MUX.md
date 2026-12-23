# Segment encoding, chain sync sends and state query factories

- `MuxSegmentCodec.Encode` throws `ArgumentException` when the length of a segment's payload differs from the `PayloadLength` of its header, where it returned a frame sized by the header; a caller sets `PayloadLength` to the payload's length.
