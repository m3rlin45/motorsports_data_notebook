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

# The existing M0 science process receives decoded Arrow data through its standard input.
FROM ghcr.io/astral-sh/uv:0.14-python3.13-trixie-slim AS science
WORKDIR /src
COPY pyproject.toml uv.lock README.md ./
COPY src/ src/
RUN UV_PROJECT_ENVIRONMENT=/app uv sync --frozen --no-dev --extra tire-etl --no-install-package libxrk --no-install-package libibt --no-editable --compile-bytecode --package motorsports-data-notebook

FROM python:3.13-slim-trixie
COPY --from=native /src/cloud/Parser/target/release/cloud-parser /cloud-parser
COPY --from=science /app /app
COPY data/telemetry/channels.yaml /app/lib/python3.13/data/telemetry/channels.yaml
ENV PATH=/app/bin:/usr/local/bin:/usr/bin:/bin
USER 65532:65532
ENTRYPOINT ["/cloud-parser"]
CMD ["serve"]
