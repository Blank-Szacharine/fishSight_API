# fishSight API (with the FinSnap admin page at /admin/). See DOCKER.md.
#   docker compose up -d --build        (uses docker-compose.yml and .env)

# ---- Build ----
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Restore first, so package downloads are cached until the project file changes.
COPY fishSight_API/fishSight_API.csproj fishSight_API/
RUN dotnet restore fishSight_API/fishSight_API.csproj

COPY fishSight_API/ fishSight_API/
RUN dotnet publish fishSight_API/fishSight_API.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

# ---- Run ----
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app
COPY --from=build /app/publish .

# Photos sent from the app are kept here (mount a volume so they survive new containers).
RUN mkdir -p /app/App_Data/submissions && chown -R "$APP_UID" /app/App_Data
VOLUME /app/App_Data

ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

# Run as the image's non-root user.
USER $APP_UID
ENTRYPOINT ["dotnet", "fishSight_API.dll"]
