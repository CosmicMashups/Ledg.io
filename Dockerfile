# Build once, run the same image on every environment (local, staging, production).
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY src/Ledg.Migrations/Ledg.Migrations.csproj src/Ledg.Migrations/
COPY src/Ledg.Api/Ledg.Api.csproj src/Ledg.Api/
RUN dotnet restore src/Ledg.Api/Ledg.Api.csproj
COPY db ./db
COPY src ./src
RUN dotnet publish src/Ledg.Api/Ledg.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
# fonts for PDF reports (PDFsharp ships none)
RUN apt-get update && apt-get install -y --no-install-recommends fonts-dejavu-core && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080 DOTNET_gcServer=0
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "Ledg.Api.dll"]
