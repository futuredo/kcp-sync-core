# Third-party notices

## kcp2k low-level core

- Upstream: `https://github.com/MirrorNetworking/kcp2k`
- Vendored revision: `66efda6686f649838d42f078fbaabf56ac449de4`
- Upstream release history at checkout: V1.41
- Included scope: low-level KCP state machine and its pool/segment helpers only; socket/high-level code is excluded.
- License: MIT. See `kcp2k/LICENSE`.

The local `KcpLoopbackTransport` is original adapter code. It sends client input through the
vendored KCP state machine while state snapshots remain unreliable/sequenced, matching the
different delivery semantics required by prediction input and transient world snapshots.

Local patch on the vendored state machine: `Kcp.DiscardImpossibleHeadSegments` removes a
receive-queue prefix whose fragment count cannot fit in `rcv_wnd`. Upstream V1.41 leaves
`PeekSize` negative for that prefix and blocks every later reliable message. Fragmented
messages that still fit in the window are unchanged. No other KCP behavior is intentionally
modified.

## Noto Sans SC

- Upstream: `https://github.com/google/fonts/tree/main/ofl/notosanssc`
- Included file: `Runtime/Resources/Fonts/NotoSansSC-Variable.ttf`
- Purpose: reproducible Simplified Chinese and Latin glyph rendering in the Runtime HUD and world labels.
- License: SIL Open Font License 1.1. See `Runtime/Resources/Fonts/OFL.txt`.
