# One image: the .NET API also serves the Angular app, so everything runs on one port.
#
#   docker compose up --build -d                 -> run it (see docker-compose.yml)
#   ./build-release.ps1                          -> download builds (uses the "release" target)

# ---- Angular app -------------------------------------------------------------
FROM node:24-alpine AS web
WORKDIR /web
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY frontend/ ./
RUN npm run build

# ---- API source + the built web pages in wwwroot -------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS source
WORKDIR /src
COPY backend/JobTracker.Api/ ./
RUN rm -rf wwwroot
COPY --from=web /web/dist/job-tracker/browser ./wwwroot

# ---- Docker image -----------------------------------------------------------------
FROM source AS build
RUN dotnet publish -c Release -o /app -p:DebugType=none

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_URLS=http://+:8080 \
    DataDirectory=/app/data
EXPOSE 8080
ENTRYPOINT ["dotnet", "JobTracker.dll"]

# ---- Download builds: one self-contained program per platform ------------------------
# docker build --target release --build-arg RID=win-x64 --output type=local,dest=dist .
FROM source AS publish-release
ARG RID=win-x64
RUN dotnet publish -c Release -r ${RID} --self-contained true \
      -p:PublishSingleFile=true -p:DebugType=none \
      -o /out/JobTracker-${RID}

FROM scratch AS release
COPY --from=publish-release /out/ /

# Keep the Docker image the default target.
FROM runtime
