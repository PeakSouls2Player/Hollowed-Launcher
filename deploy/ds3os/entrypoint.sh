#!/bin/sh
# Writes our settings into ds3os's config.json (keeping everything else), starts the server,
# and publishes its public key to /keys/$DSOS_KEY_NAME.public.key for DSCollection.Server.
set -eu

: "${DSOS_GAME_TYPE:?set DarkSouls3 or DarkSouls2}"
: "${DSOS_KEY_NAME:?set a name for the published key, e.g. ds3}"
: "${COLLECTION_ADMISSION_URL:?set the DSCollection.Server admission URL}"
: "${COLLECTION_INTERNAL_KEY:?set the shared internal key}"

saved=/opt/ds3os/Saved/default
config=$saved/config.json
mkdir -p "$saved"
[ -s "$config" ] || echo '{}' > "$config"

jq \
  --arg game "$DSOS_GAME_TYPE" \
  --arg name "${DSOS_SERVER_NAME:-DSCollection}" \
  --arg host "${DSOS_HOSTNAME:-}" \
  --arg lan "${DSOS_PRIVATE_HOSTNAME:-}" \
  --arg url "$COLLECTION_ADMISSION_URL" \
  --arg key "$COLLECTION_INTERNAL_KEY" \
  --argjson login "${DSOS_LOGIN_PORT:-50050}" \
  --argjson auth "${DSOS_AUTH_PORT:-50000}" \
  --argjson gameport "${DSOS_GAME_PORT:-50010}" \
  --argjson web "${DSOS_WEBUI_PORT:-50005}" \
  '. + {
     GameType: $game, ServerName: $name, ServerDescription: "Private DSCollection server.",
     ServerHostname: $host, ServerPrivateHostname: $lan,
     Advertise: false, SupportSharding: false,
     CollectionAdmissionUrl: $url, CollectionAdmissionKey: $key,
     LoginServerPort: $login, AuthServerPort: $auth, GameServerPort: $gameport, WebUIServerPort: $web
   }' "$config" > "$config.tmp"
mv "$config.tmp" "$config"

./Server &
pid=$!
trap 'kill -TERM "$pid" 2>/dev/null' TERM INT

# The key pair is created on first start; copy only the public half out.
i=0
while [ ! -s "$saved/public.key" ] && [ $i -lt 60 ] && kill -0 "$pid" 2>/dev/null; do
  sleep 1; i=$((i + 1))
done
if [ -s "$saved/public.key" ]; then
  cp "$saved/public.key" "/keys/$DSOS_KEY_NAME.public.key.tmp"
  mv "/keys/$DSOS_KEY_NAME.public.key.tmp" "/keys/$DSOS_KEY_NAME.public.key"
fi

wait "$pid"
