# One image: the .NET API also serves the Angular app, so everything runs on one port.
#
#   docker compose up --build -d                 -> run it (see docker-compose.yml)
#   ./build-release.ps1                          -> download builds (uses the "release" target)
#   docker build --target test .                 -> run all the tests
#   ./run-evals.ps1                              -> measure the chat's AI (uses the "evals" target)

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
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DataDirectory=/app/data
EXPOSE 8080
ENTRYPOINT ["dotnet", "JobTracker.dll"]

# ---- Download builds: one self-contained program per platform ------------------------
# docker build --target release --build-arg RID=win-x64 --output type=local,dest=dist .
# VERSION overrides the version in the .csproj, for example to try an in-app update between two builds.
FROM source AS publish-release
ARG RID=win-x64
ARG VERSION=
RUN dotnet publish -c Release -r ${RID} --self-contained true \
      -p:PublishSingleFile=true -p:DebugType=none ${VERSION:+-p:Version=$VERSION} \
      -o /out/JobTracker-${RID}

FROM scratch AS release
COPY --from=publish-release /out/ /

# ---- The AI evaluation, with the program it tests (run-evals.ps1 builds and runs it) ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS publish-evals
ARG RID=win-x64
WORKDIR /src
COPY backend/JobTracker.Evals/ ./
RUN dotnet publish -c Release -r ${RID} --self-contained true -p:DebugType=none -o /out/evals

FROM scratch AS evals
COPY --from=publish-release /out/ /
COPY --from=publish-evals /out/ /

# ---- Tests: docker build --target test . -----------------------------------------
# Runs the web page tests (Vitest), then the API tests (xUnit). The build fails if any test fails.
FROM node:24-alpine AS test-web
WORKDIR /web
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY frontend/ ./
RUN npm test

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS test
WORKDIR /src
COPY backend/ ./
RUN dotnet test JobTracker.Api.Tests --nologo
# Make this stage depend on the web tests too.
COPY --from=test-web /web/package.json /tmp/web-tests-passed

# Keep the Docker image the default target.
FROM runtime
