# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# copy csproj and restore first
COPY ArPlatform.Api/*.csproj ./ArPlatform.Api/
RUN dotnet restore ./ArPlatform.Api/ArPlatform.Api.csproj

# copy everything and publish
COPY . .
WORKDIR /src/ArPlatform.Api
RUN dotnet publish -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

# listen on container port 8080
ENV ASPNETCORE_URLS=http://0.0.0.0:8080

COPY --from=build /app/publish ./
EXPOSE 8080

ENTRYPOINT ["dotnet", "ArPlatform.Api.dll"]
