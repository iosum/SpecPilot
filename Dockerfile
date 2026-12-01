# ===== Stage 1: Build & Publish (.NET 10 Linux 跨平台建置) =====
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/SpecPilot.Web/SpecPilot.Web.csproj src/SpecPilot.Web/
RUN dotnet restore src/SpecPilot.Web/SpecPilot.Web.csproj -p:TargetFramework=net10.0

COPY src/SpecPilot.Web/ src/SpecPilot.Web/
RUN dotnet publish src/SpecPilot.Web/SpecPilot.Web.csproj \
    -p:TargetFramework=net10.0 \
    -c Release \
    -o /app/publish \
    --no-restore

# ===== Stage 2: Slim Runtime (含 FFmpeg + poppler-utils + 健康探針) =====
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# 安裝 FFmpeg（F18 長錄音切片）、poppler-utils（Linux 掃描 PDF 轉 PNG）與 curl（Docker HEALTHCHECK）
RUN apt-get update && apt-get install -y --no-install-recommends \
        ffmpeg \
        poppler-utils \
        curl \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish ./
COPY demo-data ./demo-data
COPY n8n ./n8n

RUN mkdir -p /app/App_Data && chown -R app:app /app

ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DemoData__Path=/app/demo-data

EXPOSE 8080

# Docker 原生健康檢查：每 30 秒探測 GET /health
HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 \
    CMD curl -fsS http://localhost:8080/health || exit 1

USER app
ENTRYPOINT ["dotnet", "SpecPilot.Web.dll"]
