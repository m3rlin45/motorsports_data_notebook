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
COPY Check/ Check/
RUN dotnet publish Server/InfernoCloud.Server.csproj -c Release -o /app/server -p:InfernoCommit="${COMMIT}" \
 && dotnet publish SignIn/InfernoCloud.SignIn.csproj -c Release -o /app/signin -p:InfernoCommit="${COMMIT}" \
 && dotnet publish Schema/InfernoCloud.Schema.csproj -c Release -o /app/schema -p:InfernoCommit="${COMMIT}" \
 && dotnet publish Jobs/InfernoCloud.Jobs.csproj -c Release -o /app/jobs -p:InfernoCommit="${COMMIT}" \
 && dotnet publish Master/InfernoCloud.Master.csproj -c Release -o /app/master -p:InfernoCommit="${COMMIT}"
# The reference check (#443 K10.4), on the programs exactly as the image will hold them: no image
# is built of a program in which anything but the data layer refers to the database's driver, or
# which ships a library that is not on the committed list. The check itself is not in the image.
RUN dotnet run --project Check/InfernoCloud.Check.csproj -c Release -- Check/shipped.txt /app/server /app/signin /app/schema /app/jobs /app/master

# Chiseled: no shell and no package manager, and it runs as a user that is not root.
FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled
WORKDIR /app
COPY --from=build /app ./
# Cloud Run names the port in PORT; this is the port a plain `docker run` listens on.
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet"]
CMD ["server/InfernoCloud.Server.dll"]
