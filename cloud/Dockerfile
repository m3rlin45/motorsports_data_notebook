# The cloud services' image (#449; #434 B10). Built once per commit by Cloud Build, from this folder:
#   docker build --build-arg COMMIT=<sha> -t server cloud/
# The commit is compiled into every service, so the image answers it at /version wherever it runs.
#
# One image, several services: each is a program in a folder of its own, and what a container of
# the image is depends on the command it is started with (cloud/deploy/steps/lib.sh, command_of):
#   docker run server                                  the web server (the default)
#   docker run server signin/InfernoCloud.SignIn.dll   the sign-in service
#   docker run server schema/InfernoCloud.Schema.dll guard | migrate
#                                                      a run's two steps on the database, as jobs
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG COMMIT=dev
WORKDIR /src
COPY Directory.Build.props ./
COPY Data/ Data/
COPY Service/ Service/
COPY Server/ Server/
COPY SignIn/ SignIn/
COPY Schema/ Schema/
RUN dotnet publish Server/InfernoCloud.Server.csproj -c Release -o /app/server -p:InfernoCommit="${COMMIT}" \
 && dotnet publish SignIn/InfernoCloud.SignIn.csproj -c Release -o /app/signin -p:InfernoCommit="${COMMIT}" \
 && dotnet publish Schema/InfernoCloud.Schema.csproj -c Release -o /app/schema -p:InfernoCommit="${COMMIT}"

# Chiseled: no shell and no package manager, and it runs as a user that is not root.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /app ./
# Cloud Run names the port in PORT; this is the port a plain `docker run` listens on.
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet"]
CMD ["server/InfernoCloud.Server.dll"]
