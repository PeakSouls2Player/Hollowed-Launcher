# Build from the repo root: docker build -f src/DSCollection.Server/Dockerfile -t dscollection-server .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/DSCollection.Core/Online/ServerContracts.cs src/DSCollection.Core/Online/Ds3osContracts.cs src/DSCollection.Core/Online/
COPY src/DSCollection.Server/ src/DSCollection.Server/
RUN dotnet publish src/DSCollection.Server -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
VOLUME /data
ENV ASPNETCORE_URLS=http://+:8080 \
    Collection__DatabasePath=/data/dscollection.db
EXPOSE 8080
ENTRYPOINT ["dotnet", "DSCollection.Server.dll"]
