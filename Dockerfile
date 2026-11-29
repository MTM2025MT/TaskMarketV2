# TaskMarket API image. Built and started by docker-compose.yml (API + SQL Server).

# ---- build ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first (cached until a project file or package version changes).
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/TaskMarket.Domain/TaskMarket.Domain.csproj src/TaskMarket.Domain/
COPY src/TaskMarket.Application/TaskMarket.Application.csproj src/TaskMarket.Application/
COPY src/TaskMarket.Infrastructure/TaskMarket.Infrastructure.csproj src/TaskMarket.Infrastructure/
COPY src/TaskMarket.Api/TaskMarket.Api.csproj src/TaskMarket.Api/
RUN dotnet restore src/TaskMarket.Api/TaskMarket.Api.csproj

COPY src/ src/
RUN dotnet publish src/TaskMarket.Api/TaskMarket.Api.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

# ---- runtime ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Emails are written as .eml files here when no SMTP host is set; the image runs as the non-root "app" user.
RUN mkdir -p /app/App_Data/mail && chown -R app:app /app/App_Data

COPY --from=build /app/publish .

USER app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "TaskMarket.Api.dll"]
