# Hosting DSCollection online

One stack: the Collection server (Steam sign-in, friends, invites, admission) plus private
[ds3os](https://github.com/TLeonardUK/ds3os) servers for DS3 and DS2 (MIT). The ds3os fork
adds one thing: after a player's Steam ticket checks out, it asks the Collection server whether
that SteamID was admitted, and drops them if not. It also never lists itself on the public
ds3os master server.

## How a player gets in

1. The launcher signs in with Steam and calls `JoinDs3osAsync(game, collectionPassword)`.
2. The Collection server checks the password is in `AcceptedBuilds` (one per release; it is
   derived from the mod files, so edited files don't match), admits the SteamID for 12 hours,
   and returns the address and the server's public key.
3. The launcher starts the game with ds3os's `Injector.dll` (`Ds3osLauncher`), which redirects
   it to our server and switches to `.ds3os` saves.
4. ds3os validates the Steam ticket, asks `/internal/ds3os/admission`, and lets them in.

A vanilla game, a player who never signed in, or a retired build is refused at step 4 even if
it knows the address and key. The password is computed on the player's PC, so someone who
copies a valid one can still get in; that's the limit without real anti-cheat.

## Ports

| Game | Login (TCP) | Auth (TCP) | Game (UDP) | Admin web UI |
|---|---|---|---|---|
| DS3 | 50050 | 50000 | 50010 | 50005, this machine only |
| DS2 | 50150 | 50100 | 50110 | 50105, this machine only |
| Collection server | 8080 TCP (or 80/443 with Caddy) | | | |

## On a Linux VPS (Docker)

```sh
cd deploy
cp .env.example .env        # fill it in; generate the key with: openssl rand -hex 32
docker compose up -d --build                    # plain HTTP on :8080
docker compose --profile https up -d --build    # with a domain: Caddy gets a certificate
```

The first `ds3` start creates the server's key pair and publishes the public half to the
shared `ds3os-keys` volume, where the Collection server reads it. Keep the `ds3-saved` and
`ds2-saved` volumes: losing them changes the key and wipes messages and bloodstains.

## On a Windows home PC

Docker Desktop hides players' real addresses from containers, and ds3os uses them to send LAN
players to the LAN address, so run the game servers natively and only the Collection server in
Docker (or with `dotnet run`):

1. Forward the ports above on the router to this PC. Use a dynamic-DNS name if your IP changes.
2. Build the fork for Windows (upstream's CI workflow does this once the fork is on GitHub) and
   copy its `Server` folder twice, e.g. `C:\DSCollectionHost\ds3os-ds3` and `...\ds3os-ds2`.
3. In `deploy\.env` set `LAN_HOSTNAME` to this PC's LAN IP and `PUBLIC_IP` to the router's IP.
4. `docker compose -f docker-compose.yml -f docker-compose.windows.yml up -d --build collection`
5. With Steam running: `.\windows\Start-Ds3os.ps1 -ServerDir C:\DSCollectionHost\ds3os-ds3 -Game Ds3 -Hostname <name> -InternalKey <key>` and the same with `-Game Ds2`.

## Each release

Add the new build's Collection password as `COLLECTION_BUILD`, move the old one to
`COLLECTION_PREVIOUS_BUILD` until players have updated, then `docker compose up -d`.

## Later: PvP arena and matchmaking

ds3os already runs the games' own arenas (DS3 Undead Match, DS2 Brotherhood of Blood and
Rat King matches) and invasion matchmaking, and with admission on, everyone it matches is a
Collection player. A launcher-side queue would add a `/matchmaking` endpoint next to
`/ds3os/join` that pairs players by build and level, then sends both the same party code
through the existing invite channel. Separate rule sets (no summon limit, arena-only) fit ds3os
sharding: one more ds3os instance per rule set, each with its own entry under `Ds3os:Servers`.

## Not tested yet

- The ds3os image and the Windows Server.exe have not been built: building ds3os was blocked in
  the cloud session that wrote this. The patch is syntax-checked against upstream with g++.
- Real game connections (DS3 1.15.2, DS2 1.0.3) through the fork, and mods loaded together with
  the injector.
