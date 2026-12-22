FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY OpenServerMonitor.slnx ./
COPY src/OpenServerMonitor.Shared/OpenServerMonitor.Shared.csproj src/OpenServerMonitor.Shared/
COPY src/OpenServerMonitor.Data/OpenServerMonitor.Data.csproj src/OpenServerMonitor.Data/
COPY src/OpenServerMonitor.WebApi/OpenServerMonitor.WebApi.csproj src/OpenServerMonitor.WebApi/
RUN dotnet restore src/OpenServerMonitor.WebApi/OpenServerMonitor.WebApi.csproj
COPY src/ src/
RUN dotnet publish src/OpenServerMonitor.WebApi/OpenServerMonitor.WebApi.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app
RUN mkdir -p /app/installers
COPY --from=build /app/publish .
EXPOSE 5200
ENV Urls=http://0.0.0.0:5200
ENTRYPOINT ["dotnet", "openservermonitor-webapi.dll"]
