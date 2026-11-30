FROM node:22-bookworm-slim AS web
WORKDIR /src/web
COPY app/web/package*.json ./
RUN npm ci
COPY app/web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS api
WORKDIR /src/app
COPY app/domain/Playback.Domain.csproj domain/
COPY app/application/Playback.Application.csproj application/
COPY app/infrastructure/Playback.Infrastructure.csproj infrastructure/
COPY app/api/Playback.Api.csproj api/
RUN dotnet restore api/Playback.Api.csproj
COPY app/domain/ domain/
COPY app/application/ application/
COPY app/infrastructure/ infrastructure/
COPY app/api/ api/
WORKDIR /src/app/api
RUN dotnet publish -c Release --no-restore -o /publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
ENV ASPNETCORE_ENVIRONMENT=Production \
    ENVIRONMENT=prod \
    PORT=8080
COPY --from=api /publish/ ./
COPY --from=web /src/web/dist/ ./wwwroot/
RUN mkdir -p /data/audio /data/local-capture /data/keys && chown -R $APP_UID:$APP_UID /data
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Playback.Api.dll"]
