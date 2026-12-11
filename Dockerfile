# Build once, run the same image on every environment (local, staging, production).
FROM node:22 AS web
WORKDIR /src
COPY src/web/package.json src/web/package-lock.json src/web/
RUN npm ci --prefix src/web
COPY src/web src/web
COPY docs/openapi.json docs/
RUN npm run build --prefix src/web

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY src/Ledg.Migrations/Ledg.Migrations.csproj src/Ledg.Migrations/
COPY src/Ledg.Api/Ledg.Api.csproj src/Ledg.Api/
RUN dotnet restore src/Ledg.Api/Ledg.Api.csproj
COPY db ./db
COPY src ./src
RUN dotnet publish src/Ledg.Api/Ledg.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
# fonts for PDF reports (PDFsharp ships none); age, rclone and pg_dump for the operations jobs.
# pg_dump must be at least the server's major version, so it comes from the PostgreSQL project's repository.
RUN apt-get update && apt-get install -y --no-install-recommends fonts-dejavu-core age rclone ca-certificates postgresql-common \
 && /usr/share/postgresql-common/pgdg/apt.postgresql.org.sh -y \
 && apt-get install -y --no-install-recommends postgresql-client-17 \
 && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
COPY --from=web /src/src/web/dist ./wwwroot
ENV ASPNETCORE_URLS=http://+:8080 DOTNET_gcServer=0
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "Ledg.Api.dll"]
