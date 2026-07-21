# Deep Hollow

An original mining-site mod used to exercise the public OFS SDK. Once a host is
in the Factory, it creates an entrance near the local player. Interact with the
orange entrance marker or press `F8` to travel to the site. The site contains
server-authoritative vanilla ore nodes and a return marker.

No extracted game assets are included.

The site is built entirely at runtime from SDK-owned mesh and material
resources. It temporarily replaces the active vanilla mining-area singleton,
then restores that object before returning to the Factory. Multiplayer is
intentionally disabled until ownership and replication have been tested with
multiple clients.

Dependent mods can acquire the mining field through the process-local
`deep-hollow/mining-field/acquire` message and release it with
`deep-hollow/mining-field/release`. Leases are keyed by sender mod ID, are
idempotent, and keep the server-authoritative nodes alive without teleporting
the local player.

## Build

```powershell
./eng/verify.ps1
```

The script downloads the pinned OFS SDK package, verifies its SHA-256 digest,
and writes the mod files to `artifacts/dist`.

Licensed under the MIT License.
