FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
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

FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime
WORKDIR /app
# curl is used by the container health check.
RUN apt-get update && apt-get install -y --no-install-recommends curl && rm -rf /var/lib/apt/lists/*
COPY --from=build /app ./
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "HauntOps.Api.dll"]
