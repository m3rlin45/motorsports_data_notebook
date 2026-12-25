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
#   docker run server jobs/InfernoCloud.Jobs.dll run    the job runner's hourly run, as a job
#   docker run server master/InfernoCloud.Master.dll   the master tool, the operator's service
#   docker run server worker/InfernoCloud.Worker.dll   the import worker, called by Cloud Tasks
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG COMMIT=dev
WORKDIR /src
COPY Directory.Build.props ./
COPY Data/ Data/
COPY Service/ Service/
COPY Server/ Server/
COPY SignIn/ SignIn/
COPY Schema/ Schema/
COPY Jobs/ Jobs/
COPY Master/ Master/
COPY Worker/ Worker/
COPY Check/ Check/
RUN dotnet publish Server/InfernoCloud.Server.csproj -c Release -o /app/server -p:InfernoCommit="${COMMIT}" \
 && dotnet publish SignIn/InfernoCloud.SignIn.csproj -c Release -o /app/signin -p:InfernoCommit="${COMMIT}" \
 && dotnet publish Schema/InfernoCloud.Schema.csproj -c Release -o /app/schema -p:InfernoCommit="${COMMIT}" \
 && dotnet publish Jobs/InfernoCloud.Jobs.csproj -c Release -o /app/jobs -p:InfernoCommit="${COMMIT}" \
 && dotnet publish Master/InfernoCloud.Master.csproj -c Release -o /app/master -p:InfernoCommit="${COMMIT}" \
 && dotnet publish Worker/InfernoCloud.Worker.csproj -c Release -o /app/worker -p:InfernoCommit="${COMMIT}"
RUN dotnet run --project Check/InfernoCloud.Check.csproj -c Release -- Check/shipped.txt /app/server /app/signin /app/schema /app/jobs /app/master /app/worker

FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled
WORKDIR /app
# Race planning validates venue time zones against the system's IANA database.
COPY --from=build /usr/share/zoneinfo/ /usr/share/zoneinfo/
COPY --from=build /app ./
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet"]
CMD ["server/InfernoCloud.Server.dll"]
