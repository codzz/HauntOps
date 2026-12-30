# The demo data (DEMO DATA) lives outside this folder. docker-compose.yml passes it as the build context "demo", which takes
# the place of this empty stage: docker build --build-context demo=demo services/api
FROM scratch AS demo

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY HauntOps.sln ./
COPY HauntOps.Domain/HauntOps.Domain.csproj HauntOps.Domain/
COPY HauntOps.Contracts/HauntOps.Contracts.csproj HauntOps.Contracts/
COPY HauntOps.Application/HauntOps.Application.csproj HauntOps.Application/
COPY HauntOps.Infrastructure/HauntOps.Infrastructure.csproj HauntOps.Infrastructure/
COPY HauntOps.Api/HauntOps.Api.csproj HauntOps.Api/
RUN dotnet restore HauntOps.Api/HauntOps.Api.csproj
COPY HauntOps.Domain/ HauntOps.Domain/
COPY HauntOps.Contracts/ HauntOps.Contracts/
COPY HauntOps.Application/ HauntOps.Application/
COPY HauntOps.Infrastructure/ HauntOps.Infrastructure/
COPY HauntOps.Api/ HauntOps.Api/
RUN dotnet publish HauntOps.Api/HauntOps.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
# curl is used by the container health check.
RUN apt-get update && apt-get install -y --no-install-recommends curl && rm -rf /var/lib/apt/lists/*
COPY --from=build /app ./
COPY --from=demo / /demo/
# Keys that sign session cookies. Compose mounts a volume here so sessions survive container recreation (upgrades).
# Created in the image so the volume starts owned by the app user.
RUN mkdir -p /home/app/.aspnet/DataProtection-Keys && chown -R "$APP_UID" /home/app/.aspnet
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "HauntOps.Api.dll"]
