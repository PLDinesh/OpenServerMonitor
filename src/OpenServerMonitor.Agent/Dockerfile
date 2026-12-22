FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY OpenServerMonitor.slnx ./
COPY src/OpenServerMonitor.Shared/OpenServerMonitor.Shared.csproj src/OpenServerMonitor.Shared/
COPY src/OpenServerMonitor.Agent/OpenServerMonitor.Agent.csproj src/OpenServerMonitor.Agent/
RUN dotnet restore src/OpenServerMonitor.Agent/OpenServerMonitor.Agent.csproj
COPY src/ src/
RUN dotnet publish src/OpenServerMonitor.Agent/OpenServerMonitor.Agent.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/runtime:11.0 AS runtime
WORKDIR /app
RUN mkdir -p /var/lib/openservermonitor-agent
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "openservermonitor-agent.dll"]
