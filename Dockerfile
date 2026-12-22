# syntax=docker/dockerfile:1

# Official .NET 11 GA SDK. Matches global.json 11.0.100 latestFeature.
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

ENV CI=true \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=true

# Blazor WebAssembly builds need the wasm-tools workload.
RUN dotnet workload install wasm-tools

# Copy shared build config and project files first for restore layer caching.
COPY global.json Directory.Build.props Directory.Build.targets Directory.Packages.props .editorconfig ./
COPY src/App.Shared.RCL/App.Shared.RCL.csproj src/App.Shared.RCL/
COPY src/App.Shared.RCL.Features/App.Shared.RCL.Features.csproj src/App.Shared.RCL.Features/
COPY src/App.Web.Client/App.Web.Client.csproj src/App.Web.Client/
COPY src/App.Web/App.Web.csproj src/App.Web/

RUN dotnet restore src/App.Web/App.Web.csproj

# Copy source for the web server, WASM client, and shared RCLs, then publish.
COPY src/App.Shared.RCL/ src/App.Shared.RCL/
COPY src/App.Shared.RCL.Features/ src/App.Shared.RCL.Features/
COPY src/App.Web.Client/ src/App.Web.Client/
COPY src/App.Web/ src/App.Web/

RUN dotnet publish src/App.Web/App.Web.csproj -c Release -o /app/publish

# Official .NET 11 GA ASP.NET Core runtime.
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
WORKDIR /app

# Install curl for the container health check and prepare the writable Data Protection key ring path.
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /data/dataprotection-keys \
    && chown -R "$APP_UID:$APP_UID" /data

COPY --from=build /app/publish ./

USER $APP_UID

ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_HTTP_PORTS=""

EXPOSE 8080

HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD ["curl", "-fsS", "http://127.0.0.1:8080/health"]

ENTRYPOINT ["dotnet", "App.Web.dll"]
