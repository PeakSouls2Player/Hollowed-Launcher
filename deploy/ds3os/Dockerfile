# ds3os game server with the DSCollection admission check. One image serves DS3 and DS2;
# the game is picked at runtime (DSOS_GAME_TYPE). Build from deploy/: docker compose build
#
# By default this clones upstream ds3os at a pinned commit and applies patches/. Once the
# fork lives on GitHub, point DS3OS_REPO/DS3OS_REF at it and set APPLY_PATCHES=false.
FROM ubuntu:24.04 AS build
RUN apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -q -y \
    g++ curl zip unzip tar binutils cmake git yasm libuuid1 uuid-dev uuid-runtime ca-certificates

ARG DS3OS_REPO=https://github.com/TLeonardUK/ds3os.git
ARG DS3OS_REF=56406879a31505a71bea8c6290da370067f43659
ARG APPLY_PATCHES=true
RUN git clone ${DS3OS_REPO} /build && cd /build && git checkout ${DS3OS_REF}
COPY patches/ /patches/
RUN cd /build && if [ "$APPLY_PATCHES" = "true" ]; then git apply --whitespace=nowarn /patches/*.patch; fi
RUN cmake -S /build -B /build/intermediate/make -G "Unix Makefiles" -DCMAKE_BUILD_TYPE=Release \
    && make -C /build/intermediate/make -j"$(nproc)"

# steamclient.so, which the server needs for Steam ticket checks (same pinned image as upstream).
FROM steamcmd/steamcmd:latest@sha256:8b2511e03bb70483e32572957bcf2da3af19a4ab394d66176ee2228419834042 AS steam
RUN steamcmd +login anonymous +quit

FROM ubuntu:24.04
RUN apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -q -y --no-install-recommends ca-certificates jq \
    && rm -rf /var/lib/apt/lists/* \
    && useradd -r -s /usr/sbin/nologin -u 1000 ds3os \
    && mkdir -p /opt/ds3os/Saved/default /keys \
    && chown -R ds3os:ds3os /opt/ds3os /keys
COPY --from=build /build/bin/x64_release/ /opt/ds3os/
COPY --from=steam /root/.local/share/Steam/steamcmd/linux64/steamclient.so /opt/ds3os/steamclient.so
COPY --chmod=755 entrypoint.sh /opt/ds3os/entrypoint.sh
ENV LD_LIBRARY_PATH=/opt/ds3os
USER ds3os
WORKDIR /opt/ds3os
VOLUME ["/opt/ds3os/Saved", "/keys"]
ENTRYPOINT ["/opt/ds3os/entrypoint.sh"]
