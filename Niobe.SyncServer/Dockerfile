FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
COPY VERSION ./
COPY Niobe.Sync.Protocol/Niobe.Sync.Protocol.csproj Niobe.Sync.Protocol/
COPY Niobe.SyncServer/Niobe.SyncServer.csproj Niobe.SyncServer/
RUN dotnet restore Niobe.SyncServer/Niobe.SyncServer.csproj
COPY Niobe.Sync.Protocol/ Niobe.Sync.Protocol/
COPY Niobe.SyncServer/ Niobe.SyncServer/
RUN dotnet publish Niobe.SyncServer/Niobe.SyncServer.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:9.0
WORKDIR /app
ENV NIOBE_SYNC_PORT=7890
ENV NIOBE_SYNC_DATA_DIR=/app/data
VOLUME ["/app/data"]
EXPOSE 7890
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Niobe.SyncServer.dll"]
