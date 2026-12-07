# The cloud server's image (#449). Built once per commit by Cloud Build, from this folder:
#   docker build --build-arg COMMIT=<sha> -t server cloud/
# The commit is compiled into the server, so the image answers it at /version wherever it runs.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG COMMIT=dev
WORKDIR /src
COPY Directory.Build.props ./
COPY Server/ Server/
RUN dotnet publish Server/InfernoCloud.Server.csproj -c Release -o /app -p:InfernoCommit="${COMMIT}"

# Chiseled: no shell and no package manager, and it runs as a user that is not root.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /app ./
# Cloud Run names the port in PORT; this is the port a plain `docker run` listens on.
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "InfernoCloud.Server.dll"]
