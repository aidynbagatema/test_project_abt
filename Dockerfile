# Один образ: фронтенд (React/Vite) собирается и отдаётся самим API (ASP.NET Core).

# ---- 1. фронтенд ----
FROM node:22-alpine AS web
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

# ---- 2. backend ----
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS api
WORKDIR /repo
COPY src/ src/
RUN dotnet publish src/TestingSystem.Api/TestingSystem.Api.csproj -c Release -o /out

# ---- 3. рантайм ----
FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=api /out ./
COPY --from=web /web/dist ./wwwroot
ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_gcServer=0
# Render передаёт порт в $PORT (по умолчанию 10000)
CMD ["sh", "-c", "ASPNETCORE_URLS=http://+:${PORT:-10000} exec dotnet TestingSystem.Api.dll"]
