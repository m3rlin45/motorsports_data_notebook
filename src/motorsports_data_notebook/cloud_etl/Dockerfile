# The parser's image (#437), built by the staging run (cloud/deploy/steps/image.sh) from the repository's root.
# It starts as root so that it can decode each file as nobody (serve.py). Its account has no rights.
FROM ghcr.io/astral-sh/uv:0.14-python3.13-trixie-slim AS build
WORKDIR /src
COPY pyproject.toml uv.lock README.md ./
COPY src/ src/
RUN UV_PROJECT_ENVIRONMENT=/app uv sync --frozen --no-dev --no-editable --compile-bytecode --package motorsports-data-notebook

FROM python:3.13-slim-trixie
COPY --from=build /app /app
# tire_etl.dataset resolves the M0 registry relative to the installed package.
COPY data/telemetry/channels.yaml /app/lib/python3.13/data/telemetry/channels.yaml
ENTRYPOINT ["/app/bin/python", "-I", "-m"]
CMD ["motorsports_data_notebook.cloud_etl.serve"]
