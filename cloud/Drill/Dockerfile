FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY Directory.Build.props statements.globalconfig ./
COPY Data/ Data/
COPY Recovery/ Recovery/
COPY Drill/ Drill/
RUN dotnet publish Drill -c Release -o /out
FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled
WORKDIR /app
COPY --from=build /out ./
ENTRYPOINT ["dotnet", "InfernoCloud.Drill.dll"]
