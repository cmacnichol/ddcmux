# D7 Published Config Version Design

## Problem

`ConfigStore.SaveIfUnchanged` currently publishes a serialized configuration and then rereads the
destination to calculate the returned `ConfigVersion`. An external editor can replace the file
after the atomic move and before that reread. The method then returns the editor's version while
the caller still holds the configuration it originally saved. A later conditional save can match
the editor's version and overwrite those external bytes without reporting a conflict.

## Required invariant

The version returned from a successful conditional save identifies the exact byte payload that
`ConfigStore` atomically published. It must never be derived from a post-publication read of the
destination.

## Approved design

Serialize the configuration once with the source-generated `CmmJsonContext` into UTF-8 bytes.
Write those exact bytes to the same-directory temporary file and publish it with the existing
atomic move. Calculate the returned `ConfigVersion` from the same byte array. No destination
reread is allowed after publication.

Keep the public `SaveIfUnchanged` contract unchanged. Add one narrow internal overload that accepts
a post-publication callback. The public overload passes no callback. Core tests receive internal
access through `InternalsVisibleTo` and use the callback to replace the just-published file at the
precise interleaving point. This seam performs no production work and avoids timing-dependent
threads or polling.

The callback runs after the move succeeds and after the temporary-file path is cleared, but before
the method returns its already-derived token. If an external replacement occurs there, a later save
using the returned token must conflict and preserve the replacement.

## Alternatives considered

- Serialize to a string, write with `File.WriteAllText`, and hash separately encoded string bytes.
  Rejected because the token and published payload would depend on keeping two encoding paths in
  sync.
- Stream serialization through a hashing writer. Rejected as unnecessary complexity for the
  project's stable 4–8 MiB NativeAOT footprint and small configuration files.
- Use a racing background thread in the regression. Rejected because it would not deterministically
  prove the vulnerable post-move/pre-reread interleaving.

## Verification

Strict TDD will establish:

1. compile RED before the internal interleaving seam exists;
2. behavioral RED after adding only the seam while retaining the post-save reread;
3. GREEN after deriving the token from the serialized payload.

Focused `ConfigStore` and lifecycle tests, complete Core and CLI suites, NativeAOT publish, and an
isolated published-binary lifecycle will verify the broader contract. The stale Overlay size
comment will be changed from a fixed 2.5 MB claim to the stable 4–8 MiB budget/current range.
