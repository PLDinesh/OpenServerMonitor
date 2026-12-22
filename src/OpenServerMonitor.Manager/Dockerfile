FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY OpenServerMonitor.slnx ./
COPY src/OpenServerMonitor.Shared/OpenServerMonitor.Shared.csproj src/OpenServerMonitor.Shared/
COPY src/OpenServerMonitor.Data/OpenServerMonitor.Data.csproj src/OpenServerMonitor.Data/
COPY src/OpenServerMonitor.Manager/OpenServerMonitor.Manager.csproj src/OpenServerMonitor.Manager/
RUN dotnet restore src/OpenServerMonitor.Manager/OpenServerMonitor.Manager.csproj
COPY src/ src/
RUN dotnet publish src/OpenServerMonitor.Manager/OpenServerMonitor.Manager.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
EXPOSE 5100
ENV Urls=http://0.0.0.0:5100
ENTRYPOINT ["dotnet", "openservermonitor-manager.dll"]
