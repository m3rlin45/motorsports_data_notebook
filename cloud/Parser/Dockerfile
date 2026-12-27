# Build from the repository root. The Rust codecs use the same two releases as the desktop app.
FROM rust:1.96-slim-trixie AS native
WORKDIR /src
RUN apt-get update && apt-get install -y --no-install-recommends python3 build-essential ca-certificates
COPY uv.lock ./
COPY desktop_app_cs/tools/build_native.py desktop_app_cs/tools/
RUN python3 desktop_app_cs/tools/build_native.py --source-dir libxrk \
 && python3 desktop_app_cs/tools/build_native.py --source-dir libibt
COPY cloud/Parser/ cloud/Parser/
WORKDIR /src/cloud/Parser
RUN cargo build --release --locked

FROM debian:trixie-slim
COPY --from=native /src/cloud/Parser/target/release/cloud-parser /cloud-parser
USER 65532:65532
ENTRYPOINT ["/cloud-parser"]
CMD ["serve"]
