# SPOOR-server. Bouwen vanuit de hoofdmap van de repository:
#   docker build -f src/Spoor.Server/Dockerfile -t spoor-server .
# Draaien:
#   docker run -d -p 8080:8080 -v spoor-data:/data -e SPOOR_ADMIN_PASSWORD=... spoor-server

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/Spoor.Core/ src/Spoor.Core/
COPY src/Spoor.Server/ src/Spoor.Server/
RUN dotnet publish src/Spoor.Server/Spoor.Server.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080 \
    SPOOR_DATA=/data
VOLUME /data
EXPOSE 8080
ENTRYPOINT ["dotnet", "Spoor.Server.dll"]
