# The fake Enable Banking of development (ARCHITECTURE 6.10), built from the root of the repository by dev/docker-compose.fake-bank.yml.
# It is not the app's image and nothing of the app is in it.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY dev/FakeEnableBanking dev/FakeEnableBanking
RUN dotnet publish dev/FakeEnableBanking/FakeEnableBanking.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8090
ENTRYPOINT ["dotnet", "FakeEnableBanking.dll"]
